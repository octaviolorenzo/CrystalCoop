using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq.Expressions;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using System.Text.RegularExpressions;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

namespace CrystalCoop
{
    // Estado de la conexión, visible para el resto del mod.
    internal static class Online
    {
        public enum Role { Off, Host, Guest }
        public enum Phase { Lobby, Loading, Running }

        public static Role As = Role.Off;
        public static Phase Now = Phase.Lobby;
        public static NetPeer Net;
        public static int Tick;        // tick de la partida compartida
        public static int Delay = 4;   // ticks entre que se aprieta un botón y entra a la partida
        public static bool Running => Now == Phase.Running;
        public static int LocalPlayer => As == Role.Guest ? 2 : 1;
        public static string Notice;
    }

    // Las dos PCs corren la misma partida y solo se mandan lo que aprieta cada uno. Para que sigan iguales:
    //   - un tick avanza recién cuando llegaron las entradas de los dos
    //   - el azar de la partida arranca de la misma semilla, y las partículas usan otro
    //   - los pedazos de mapa se terminan de cargar en el mismo tick
    //   - las pantallas de carga terminan en el mismo tick
    internal static partial class Coop
    {
        private const int CHUNK_TASKS_PER_TICK = 6, CHUNK_NEAR_PRIORITY = 48, HASH_EVERY = 30;
        private const string HOST_SAVES = "SaveOnline/", GUEST_SAVES = "SaveOnlineGuest/";
        private static readonly Regex SaveFileName = new Regex(@"^(autosave|save[0-9]{1,4})\.sav$");
        private static readonly string[] SharedSettings =
            { "EnableAutoJump", "MemoryBattleCursor", "AbilityReorder", "EnableAutoTopUp", "ConfirmSetHomePoint", "ProfanityFilter", "BattleCamera" };

        private static readonly Random FxRandom = new Random();
        private static object VP1, VP2;             // dispositivos virtuales: el control de cada jugador, venga de donde venga
        private static Frame Frame1, Frame2;
        private static object _scratchState;
        private static bool _inTick, _beginAfterTick, _endAfterTick, _desynced;
        private static byte _epoch;
        private static int _seed;
        private static long _stallSince;
        private static StartInfo _pendingStart;
        private static readonly Dictionary<int, uint> Hashes = new Dictionary<int, uint>();
        private static Dictionary<string, bool> _guestSettings;

        private static readonly ConditionalWeakTable<object, object> WorkIds = new ConditionalWeakTable<object, object>();
        private static readonly List<KeyValuePair<int, object>> Work = new List<KeyValuePair<int, object>>();
        private static int _workCount;

        private static Type TBGThread;
        private static FieldInfo BG_complete, W_scheduler, VS_tasks, VS_pool, RND_inext, RND_seeds, ID_pressedDirection;
        private static FieldInfo WL_slot, WL_backup, WL_err, WL_progressType, WL_bgThread, SDM_saveDir, GS_SavePath, SS_UserData, WTI_flagStart;
        private static MethodInfo VS_ProcessTask, VS_ScheduleTask, WL_Setup, WL_UpdateInput, WM_HideAll, SDM_LoadAllHeaders, ID_IsInputDown, SF_GetVoxelField;
        private static PropertyInfo GS_VersionString;
        private static object SceneActiveState, TypeSelect;
        private static ITaskPump _pump;

        private sealed class StartInfo
        {
            public byte Epoch; public int Delay, Seed, Slot; public bool Backup;
            public readonly Dictionary<string, bool> Settings = new Dictionary<string, bool>();
            public float Tether; public string P1, P2;
            public readonly List<KeyValuePair<string, byte[]>> Saves = new List<KeyValuePair<string, byte[]>>();
        }

        // ---------------- instalación ----------------

        private static void InstallOnline(Assembly game, Harmony h)
        {
            if (Online.As == Online.Role.Off) return;
            Type T(string n) => game.GetType(n, true);
            Type tScheduler = T("Sang.Voxel.VoxelTaskScheduler");
            Type tWindowLoad = T("Sang.Window.Title.WindowLoad");
            Type tSaves = T("Sang.PartyData.SaveDataManager");
            Type tUserData = T("Sang.PartyData.UserData");
            Type tGameMain = T("Sang.GameMain");
            Type tInputType = T("Sang.Input.InputType");
            Type tTextInput = T("Sang.Window.Shared.WindowTextInput");
            TBGThread = T("Sang.Common.BGThread");

            BG_complete = F(TBGThread, "_isWorkComplete");
            W_scheduler = F(TVoxelWorld, "_scheduler");
            VS_tasks = F(tScheduler, "_tasks");
            VS_pool = F(tScheduler, "_pool");
            VS_ProcessTask = OnlyMethod(tScheduler, "ProcessTask");
            VS_ScheduleTask = OnlyMethod(tScheduler, "ScheduleTask");
            _pump = (ITaskPump)Activator.CreateInstance(typeof(TaskPump<>).MakeGenericType(T("Sang.Voxel.VoxelTask")));
            ID_pressedDirection = F(TInputDevice, "_pressedDirection");
            ID_IsInputDown = M(TInputDevice, "IsInputDown", tInputType);
            TypeSelect = Enum.Parse(tInputType, "Select");
            // El estado interno de System.Random entra en el control de sincronía (solo existe con estos nombres en .NET Framework).
            RND_inext = typeof(Random).GetField("inext", BindingFlags.Instance | BindingFlags.NonPublic);
            RND_seeds = typeof(Random).GetField("SeedArray", BindingFlags.Instance | BindingFlags.NonPublic);

            WL_slot = F(tWindowLoad, "_asyncLoadSlot");
            WL_backup = F(tWindowLoad, "_asyncLoadBackup");
            WL_err = F(tWindowLoad, "_asyncLoadErrCode");
            WL_progressType = F(tWindowLoad, "_progressType");
            WL_bgThread = F(tWindowLoad, "_bgThread");
            SDM_LoadAllHeaders = M(tSaves, "LoadAllHeaders");
            WL_Setup = M(tWindowLoad, "Setup", SDM_LoadAllHeaders.ReturnType);
            WL_UpdateInput = M(tWindowLoad, "UpdateInput", TInputState);
            WM_HideAll = M(Scene_WindowManager.FieldType, "HideAllWindowsInstant");
            SDM_saveDir = F(tSaves, "_saveDir");
            GS_SavePath = F(T("Sang.GameSystem"), "SavePath");
            GS_VersionString = AccessTools.Property(T("Sang.GameSystem"), "VersionString") ?? throw Missing("GameSystem.VersionString");
            SS_UserData = F(TSangServices, "UserData");
            WTI_flagStart = F(tTextInput, "_flagStartTextInputMode");
            SF_GetVoxelField = M(T("Sang.Scene.SceneField"), "GetVoxelField");
            SceneActiveState = Enum.Parse(T("Sang.Scene.SceneState"), "Active");

            h.Patch(M(tGameMain, "UpdateTimeStep"), prefix: HM(nameof(TimeStep_Prefix)), postfix: HM(nameof(TimeStep_Postfix)));
            h.Patch(OnlyMethod(TVoxelField, "SetupAsync"), prefix: HM(nameof(OnlineSetupAsync_Prefix)));
            Post(h, M(TVoxelField, "Setup"), nameof(OnlineSetup_Postfix));
            h.Patch(M(TVoxelField, "Update"), prefix: HM(nameof(OnlineFieldUpdate_Prefix)),
                postfix: new HarmonyMethod(typeof(Coop).GetMethod(nameof(OnlineFieldUpdate_Postfix), BindingFlags.Static | BindingFlags.NonPublic)) { priority = Priority.Last });
            Post(h, M(TBGThread, "Run", typeof(System.Threading.ThreadStart)), nameof(WorkRun_Postfix));
            h.Patch(AccessTools.PropertyGetter(TBGThread, "IsWorkComplete") ?? throw Missing("BGThread.IsWorkComplete"), prefix: HM(nameof(WorkComplete_Prefix)));
            foreach (Type t in new[] { TXInput, TKeyboardDevice })
            {
                h.Patch(M(t, "IsInputDown", tInputType), prefix: HM(nameof(InputDown_Prefix)));
                h.Patch(M(t, "GetPressedKey"), prefix: HM(nameof(PressedKey_Prefix)));
            }
            h.Patch(M(TInputDevice, "IsInputDirectionDown", tInputType), prefix: HM(nameof(DirectionDown_Prefix)));
            h.Patch(M(tTextInput, "Update"), prefix: HM(nameof(TextInput_Prefix)));
            Type tOptions = T("Sang.Window.Field.Options.WindowOptionsSelect");
            foreach (string n in new[] { "_menuItemAutoJump", "_menuItemDecreaseDifficulty", "_menuItemChangeDifficulty", "_menuItemExitToTitle", "_menuItemExitGame", "_menuItemExitBattle" })
                SharedOptions.Add(F(tOptions, n));
            MIB_IsEnabled = F(T("Sang.Window.MenuItemBase"), "IsEnabled");
            Post(h, M(tOptions, "RefreshView"), nameof(OptionsRefresh_Postfix));
            h.Patch(M(tOptions, "UpdateInput", TInputState), prefix: HM(nameof(OptionsInput_Prefix)));
            h.Patch(M(tWindowLoad, "OnPopupProgressComplete"), prefix: HM(nameof(LoadComplete_Prefix)));
            Post(h, M(tSaves, "Initialize"), nameof(SavesInitialize_Postfix));
            h.Patch(M(tUserData, "SaveUserData"), prefix: HM(nameof(SaveUserData_Prefix)), postfix: HM(nameof(SaveUserData_Postfix)));

            Type tParty = T("Sang.PartyData.Party");
            PY_PlayTime = F(tParty, "PlayTime");
            PY_timeLastSaved = F(tParty, "_timeLastSaved");
            foreach (MethodInfo m in new[] { M(tParty, "GetCurrentPlayTime"), M(tParty, "RefreshPlayTimeTimestamp"), M(tParty, "RefreshPlayTimeTimestamp", typeof(TimeSpan)), M(tParty, "GetTimeSinceLastSave") })
                h.Patch(m, transpiler: HM(nameof(PartyNow_Transpiler)));
            h.Patch(M(tParty, "RefreshPlayTimeTimestamp", typeof(TimeSpan)), prefix: HM(nameof(PlayTimeHitch_Prefix)));

            int fx = 0;
            foreach (Type t in game.GetTypes())
            {
                if (t.Namespace != "Sang.Voxel.Particle" || t.IsInterface || t.ContainsGenericParameters) continue;
                foreach (MethodInfo m in t.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (m.IsAbstract || m.GetMethodBody() == null) continue;
                    bool uses = false;
                    foreach (var i in PatchProcessor.ReadMethodBody(m)) if (Equals(i.Value, GS_Random)) { uses = true; break; }
                    if (!uses) continue;
                    h.Patch(m, transpiler: HM(nameof(FxRandom_Transpiler)));
                    fx++;
                }
            }
            Log.Write("Online: " + Online.As + ", " + fx + " efectos de partículas con azar propio.");
        }

        private static MethodInfo OnlyMethod(Type t, string name)
        {
            foreach (MethodInfo m in t.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                if (m.Name == name) return m;
            throw Missing(t.Name + "." + name);
        }

        private static IEnumerable<CodeInstruction> FxRandom_Transpiler(IEnumerable<CodeInstruction> code)
        {
            FieldInfo mine = AccessTools.Field(typeof(Coop), nameof(FxRandom));
            foreach (CodeInstruction i in code)
            {
                if (i.opcode == OpCodes.Ldsfld && Equals(i.operand, GS_Random)) i.operand = mine;
                yield return i;
            }
        }

        public static void Connect(string address, int port)
        {
            string game = (string)GS_VersionString.GetValue(null, null);
            string version = "mod " + typeof(Coop).Assembly.GetName().Version.ToString(3) + ", game " + game;
            Online.Net = new NetPeer(Online.As == Online.Role.Host, address, port, version);
            Log.Write("Online: " + (Online.As == Online.Role.Host ? "espero al amigo en el puerto " + port : "me conecto a " + address + ":" + port) + " (" + version + ")");
        }

        // ---------------- tick compartido ----------------

        private static bool TimeStep_Prefix()
        {
            _inTick = false;
            NetPeer net = Online.Net;
            if (net == null) return true;
            if (net.Error != null) { StopOnline(net.Error); return true; }
            if (!Online.Running)
            {
                Guard(PollStart);
                return true;
            }
            if (!net.TryTheirs(Online.Tick, 3, out Frame theirs))
            {
                if (_stallSince == 0) _stallSince = Environment.TickCount | 1;
                return false; // el tick no avanza; la ventana sigue respondiendo y dibujando
            }
            _stallSince = 0;
            _inTick = true;
            Frame mine = net.Mine(Online.Tick);
            Frame1 = Online.LocalPlayer == 1 ? mine : theirs;
            Frame2 = Online.LocalPlayer == 1 ? theirs : mine;
            FillDevice(VP1, Frame1);
            FillDevice(VP2, Frame2);
            return true;
        }

        private static void TimeStep_Postfix()
        {
            if (_beginAfterTick) { _beginAfterTick = false; Guard(BeginRunning); return; }
            if (!_inTick) return;
            _inTick = false;
            Guard(() =>
            {
                PumpChunks(false);
                NetPeer net = Online.Net;
                // Mientras una carga corre en segundo plano, el azar puede ir por distinto lugar en cada PC: se compara después.
                bool loading = Frame1.Done != (byte)_workCount || Frame2.Done != (byte)_workCount;
                if (Online.Tick % HASH_EVERY == 0 && !loading)
                {
                    uint hash = StateHash();
                    Hashes[Online.Tick] = hash;
                    Hashes.Remove(Online.Tick - HASH_EVERY * 60);
                    net.SetHash(Online.Tick, hash);
                }
                CheckSync(net);
                Online.Tick++;
                net.Forget(Online.Tick);
            });
            if (_endAfterTick)
            {
                _endAfterTick = false;
                Guard(StopSharedClock);
                Online.Now = Online.Phase.Lobby;
                Online.Net.End();
                Pred = null;
                Log.Write("Online: volvimos al título, tick " + Online.Tick + ".");
            }
        }

        private static void CheckSync(NetPeer net)
        {
            if (_desynced || !net.PeerHash(out int tick, out uint theirs) || !Hashes.TryGetValue(tick, out uint mine) || mine == theirs) return;
            _desynced = true;
            Online.Notice = "The two games no longer match. Save, go back to the title and load again.";
            Log.Write("Online: las partidas se separaron en el tick " + tick + " (acá " + mine.ToString("x8") + ", allá " + theirs.ToString("x8") + "). " + DescribeState());
        }

        private static void BeginRunning()
        {
            PumpChunks(true);
            GS_Random.SetValue(null, new Random(_seed));
            Online.Tick = 0;
            StartSharedClock();
            Hashes.Clear();
            Work.Clear();
            _workCount = 0;
            _desynced = false;
            _stallSince = 0;
            Pred = null;
            VP1 = NewVirtualDevice();
            VP2 = NewVirtualDevice();
            Online.Net.Begin(_epoch, Online.Delay);
            Online.Notice = null;
            Online.Now = Online.Phase.Running;
            Log.Write("Online: empieza la partida compartida. Demora de entradas: " + Online.Delay + " ticks. Jugador " + Online.LocalPlayer + ".");
        }

        private static void StopOnline(string why)
        {
            bool was = Online.Running;
            if (was) Guard(StopSharedClock);
            Log.Write("Online: conexión terminada (" + why + "), tick " + Online.Tick + ".");
            Online.Now = Online.Phase.Lobby;
            Online.Net.End();
            Pred = null;
            _pendingStart = null;
            _beginAfterTick = _endAfterTick = false;
            _stallSince = 0;
            Online.Notice = why + (was ? ". You can keep playing alone." : "");
            Online.Net.Dispose();
            Online.Net = null;
        }

        // ---------------- tiempo jugado ----------------

        // El tiempo jugado decide cosas de la partida (cuándo crecen los cultivos, qué pregunta el menú de guardar).
        // En la partida compartida lo marcan los ticks, no el reloj de cada PC.
        private static readonly DateTime SharedEpoch = new DateTime(2000, 1, 1);
        private static FieldInfo PY_PlayTime, PY_timeLastSaved;
        private static TimeSpan _loadedPlayTime;

        private static DateTime PartyNow() => Online.Running ? SharedEpoch.AddTicks(Online.Tick * (TimeSpan.TicksPerSecond / 60)) : DateTime.Now;

        private static IEnumerable<CodeInstruction> PartyNow_Transpiler(IEnumerable<CodeInstruction> code)
        {
            MethodInfo now = AccessTools.PropertyGetter(typeof(DateTime), nameof(DateTime.Now)), mine = AccessTools.Method(typeof(Coop), nameof(PartyNow));
            foreach (CodeInstruction i in code)
            {
                if (Equals(i.operand, now)) i.operand = mine;
                yield return i;
            }
        }

        // El juego descuenta los tirones de cada PC; los ticks compartidos no los cuentan.
        private static bool PlayTimeHitch_Prefix() => !Online.Running;

        private static void StartSharedClock()
        {
            object party = SS_Party.GetValue(null);
            PY_PlayTime.SetValue(party, _loadedPlayTime);
            PY_timeLastSaved.SetValue(party, SharedEpoch);
        }

        // Pasa el tiempo jugado de vuelta al reloj de la PC. Se llama con la partida compartida todavía en marcha.
        private static void StopSharedClock()
        {
            object party = SS_Party.GetValue(null);
            if (party == null) return;
            PY_PlayTime.SetValue(party, (TimeSpan)PY_PlayTime.GetValue(party) + (PartyNow() - (DateTime)PY_timeLastSaved.GetValue(party)));
            PY_timeLastSaved.SetValue(party, DateTime.Now);
        }

        // ---------------- entradas ----------------

        private static object NewInputState() => Activator.CreateInstance(TInputState, true);

        private static object NewVirtualDevice()
        {
            // Del mismo tipo que el que usa cada uno, para que las ayudas de botones muestren el control local.
            object last = IS_Device.GetValue(IM_Player1.GetValue(null));
            Type t = TKeyboardDevice.IsInstanceOfType(last) ? TKeyboardDevice : TXInput;
            object dev = FormatterServices.GetUninitializedObject(t);
            ID_InputState.SetValue(dev, NewInputState());
            ID_pressedDirection.SetValue(dev, new bool[4]);
            return dev;
        }

        private static bool IsVirtual(object dev) => dev != null && (dev == VP1 || dev == VP2);
        private static Frame FrameOf(object dev) => dev == VP1 ? Frame1 : Frame2;

        private static void FillDevice(object dev, Frame f) => FillState(ID_InputState.GetValue(dev), f);

        private static FieldInfo IS_Movement;
        private static void FillState(object state, Frame f)
        {
            if (IS_Movement == null) IS_Movement = F(TInputState, "InputMovement");
            var input = (bool[])IS_Input.GetValue(state);
            for (int i = 0; i < input.Length && i < 17; i++) input[i] = f.Has(i);
            IS_Movement.SetValue(state, new Vector2(f.X / 127f, f.Y / 127f));
        }

        // Lee los controles de esta PC. Los dos jugadores pueden usar teclado o cualquier mando.
        private static Frame Capture(bool windowActive)
        {
            var f = new Frame { Done = (byte)DoneWork() };
            if (!windowActive) return f;
            if (_scratchState == null) _scratchState = NewInputState();
            IS_Clear.Invoke(_scratchState, null);
            foreach (object dev in (IList)IM_deviceList.GetValue(null))
            {
                IS_Apply.Invoke(_scratchState, new[] { ID_InputState.GetValue(dev) });
                if (StartDown(dev)) f.Bits |= Frame.StartDown;
                if (BackDown(dev)) f.Bits |= Frame.BackDown;
                if ((bool)ID_IsInputDown.Invoke(dev, new[] { TypeSelect })) f.Bits |= Frame.SelectDown;
            }
            if (IS_Movement == null) IS_Movement = F(TInputState, "InputMovement");
            var input = (bool[])IS_Input.GetValue(_scratchState);
            for (int i = 0; i < input.Length && i < 17; i++) if (input[i]) f.Bits |= 1 << i;
            var move = (Vector2)IS_Movement.GetValue(_scratchState);
            f.X = Quantize(move.X);
            f.Y = Quantize(move.Y);
            return f;
        }

        private static sbyte Quantize(float v) => (sbyte)Math.Round(Math.Max(-1f, Math.Min(1f, v)) * 127f);

        private static bool BackDown(object dev) =>
            IsVirtual(dev) ? (FrameOf(dev).Bits & Frame.BackDown) != 0
                : TXInput.IsInstanceOfType(dev) && ((GamePadState)XI_currentState.GetValue(dev)).IsButtonDown(Buttons.Back);

        private static bool InputDown_Prefix(object __instance, object inputType, ref bool __result)
        {
            if (!Online.Running || !IsVirtual(__instance)) return true;
            Frame f = FrameOf(__instance);
            int i = Convert.ToInt32(inputType);
            __result = i == IN_SELECT ? (f.Bits & Frame.SelectDown) != 0 : f.Has(i);
            return false;
        }

        // Misma regla que InputDevice.IsInputDirectionDown, con el movimiento que llegó por la red.
        private static bool DirectionDown_Prefix(object __instance, object inputType, ref bool __result)
        {
            if (!Online.Running || !IsVirtual(__instance)) return true;
            Frame f = FrameOf(__instance);
            float x = f.X / 127f, y = f.Y / 127f;
            switch (Convert.ToInt32(inputType))
            {
                case IN_LEFT: __result = x <= -0.5f && y > -0.4f && y < 0.4f; return false;
                case IN_RIGHT: __result = x >= 0.5f && y > -0.4f && y < 0.4f; return false;
                case IN_UP: __result = y <= -0.5f && x > -0.4f && x < 0.4f; return false;
                case IN_DOWN: __result = y >= 0.5f && x > -0.4f && x < 0.4f; return false;
                default: return true;
            }
        }

        // Reasignar botones es de cada PC: desde una partida compartida no se puede.
        private static bool PressedKey_Prefix(object __instance, ref int? __result)
        {
            if (!Online.Running || !IsVirtual(__instance)) return true;
            __result = null;
            return false;
        }

        // Escribir nombres con el teclado físico no pasa por el control: se usa la grilla de letras.
        private static void TextInput_Prefix(object __instance)
        {
            if (Online.Running) WTI_flagStart.SetValue(__instance, false);
        }

        // Los menús son de los dos: un cambio de resolución, volumen, controles o idioma le llegaría también a la otra PC.
        // Durante la partida compartida esas opciones quedan en gris y se cambian desde el título.
        private static readonly List<FieldInfo> SharedOptions = new List<FieldInfo>();
        private static readonly HashSet<object> LockedOptions = new HashSet<object>();
        private static FieldInfo MIB_IsEnabled;

        private static bool IsPersonalOption(object window, object item)
        {
            foreach (FieldInfo f in SharedOptions) if (f.GetValue(window) == item) return false;
            return true;
        }

        private static void OptionsRefresh_Postfix(object __instance)
        {
            foreach (object item in MenuItems(__instance))
            {
                if (Online.Running && IsPersonalOption(__instance, item)) { LockedOptions.Add(item); MIB_IsEnabled.SetValue(item, false); }
                else if (LockedOptions.Remove(item)) MIB_IsEnabled.SetValue(item, true);
            }
        }

        private static void OptionsInput_Prefix(object __instance, object inputState)
        {
            if (!Online.Running) return;
            IList items = MenuItems(__instance);
            int sel = SelectedIndex(__instance);
            if (sel < 0 || sel >= items.Count || !IsPersonalOption(__instance, items[sel])) return;
            var input = (bool[])IS_Input.GetValue(inputState);
            if (input[IN_SELECT] || input[IN_LEFT] || input[IN_RIGHT]) Sound(CueDisabled);
            input[IN_SELECT] = input[IN_LEFT] = input[IN_RIGHT] = false;
        }

        // ---------------- mapa y cargas ----------------

        private interface ITaskPump { int Run(object scheduler, object tasks, object pool, int budget, int near); }

        // Procesa las tareas de carga del mapa en un punto fijo del tick. Las mallas (solo dibujo) quedan para el hilo del juego.
        private sealed class TaskPump<T> : ITaskPump where T : class
        {
            private static readonly Func<T, int> TypeOf = Getter<int>("Type"), PriorityOf = Getter<int>("Priority");
            private static readonly Func<T, object> ChunkOf = Getter<object>("Chunk"), RawType = Getter<object>("Type");

            private static Func<T, R> Getter<R>(string name)
            {
                ParameterExpression p = Expression.Parameter(typeof(T));
                return Expression.Lambda<Func<T, R>>(Expression.Convert(Expression.Field(p, F(typeof(T), name)), typeof(R)), p).Compile();
            }

            private static bool ForGame(int type) => type == 1 || type == 2 || type == 4; // InitData, LightPull, BuildMap

            public int Run(object scheduler, object tasks, object pool, int budget, int near)
            {
                var list = (LinkedList<T>)tasks;
                int done = 0;
                while (true)
                {
                    LinkedListNode<T> n = list.First;
                    while (n != null && !ForGame(TypeOf(n.Value))) n = n.Next;
                    if (n == null || (done >= budget && PriorityOf(n.Value) > near)) return done;
                    object chunk = ChunkOf(n.Value), type = RawType(n.Value);
                    list.Remove(n);
                    ((Stack<LinkedListNode<T>>)pool).Push(n);
                    object next = VS_ProcessTask.Invoke(scheduler, new[] { chunk, type });
                    if (Convert.ToInt32(next) != 0) VS_ScheduleTask.Invoke(scheduler, new[] { next, chunk, false });
                    done++;
                }
            }
        }

        private static void PumpChunks(bool all)
        {
            object scene = SM_GetScene.Invoke(SS_SceneManager.GetValue(null), new object[] { "SceneField" });
            if (!all && !Scene_State.GetValue(scene).Equals(SceneActiveState)) return;
            object field = SF_GetVoxelField.Invoke(scene, null);
            PumpWorld(VF_world.GetValue(field), all);
        }

        private static int PumpWorld(object world, bool all)
        {
            object scheduler = W_scheduler.GetValue(world);
            return _pump.Run(scheduler, VS_tasks.GetValue(scheduler), VS_pool.GetValue(scheduler), all ? int.MaxValue : CHUNK_TASKS_PER_TICK, CHUNK_NEAR_PRIORITY);
        }

        // Cargas en segundo plano que la partida espera (pasar a un combate, guardar...). Cada PC avisa con sus entradas
        // cuál terminó, y para la partida están listas en el tick en que las dos avisaron.
        private static void WorkRun_Postfix(object __instance)
        {
            if (!_inTick || !IsSharedWork(__instance)) return;
            WorkIds.Remove(__instance);
            WorkIds.Add(__instance, ++_workCount);
            Work.Add(new KeyValuePair<int, object>(_workCount, __instance));
        }

        private static bool IsSharedWork(object thread)
        {
            // El autoguardado y la carga de texturas dependen del reloj y del disco de cada PC, y la partida no los espera.
            if (_privateWork == null)
            {
                var l = new List<object>();
                object auto = F(TSangServices, "AutoSaveManager").GetValue(null);
                if (auto != null) l.Add(F(auto.GetType(), "_bgThread").GetValue(auto));
                l.Add(F(TSangServices.Assembly.GetType("Sang.Gfx.Cache", true), "_bgThread").GetValue(null));
                _privateWork = l;
            }
            return !_privateWork.Contains(thread);
        }
        private static List<object> _privateWork;

        private static int DoneWork()
        {
            while (Work.Count > 0 && (bool)BG_complete.GetValue(Work[0].Value)) Work.RemoveAt(0);
            return Work.Count > 0 ? Work[0].Key - 1 : _workCount;
        }

        private static bool WorkComplete_Prefix(object __instance, ref bool __result)
        {
            if (!_inTick || !WorkIds.TryGetValue(__instance, out object id)) return true;
            byte want = (byte)(int)id;
            __result = (sbyte)(Frame1.Done - want) >= 0 && (sbyte)(Frame2.Done - want) >= 0;
            return false;
        }

        // ---------------- campo ----------------

        private static void OnlineFieldUpdate_Prefix(object __instance)
        {
            if (_inTick) Guard(() => SetSharedCamera(__instance));
        }

        private static void OnlineFieldUpdate_Postfix(object __instance)
        {
            State s = S;
            if (!_inTick || s == null || s.Field != __instance) return;
            Guard(() =>
            {
                object eap = VF_eap.GetValue(__instance);
                bool canMove = s.FieldFree && !(bool)FS_IsPaused.GetValue(SS_FieldState.GetValue(null)) && !(bool)EAP_IsEverythingPaused.GetValue(eap) && !(bool)EAP_IsBusy.GetValue(eap);
                var pending = new Frame[Online.Delay];
                for (int i = 0; i < pending.Length; i++) pending[i] = Online.Net.Mine(Online.Tick + 1 + i);
                bool isP1 = Online.LocalPlayer == 1;
                UpdatePrediction(__instance, s.World, isP1 ? VF_player.GetValue(__instance) : s.Player2, isP1, canMove, pending);
                UpdateVisualCamera(__instance, canMove && pending.Length > 0 ? pending[pending.Length - 1] : default(Frame));
            });
        }

        private static uint StateHash()
        {
            uint h = 2166136261;
            void Add(int v) { h = (h ^ (uint)v) * 16777619; }
            void Float(float v) { Add(BitConverter.ToInt32(BitConverter.GetBytes(v), 0)); }
            void Entity(object e)
            {
                var p = (Vector3)E_Pos.GetValue(e);
                var v = (Vector3)E_Vel.GetValue(e);
                Float(p.X); Float(p.Y); Float(p.Z); Float(v.X); Float(v.Y); Float(v.Z);
            }
            State s = S;
            if (s != null)
            {
                Entity(P_Entity.GetValue(VF_player.GetValue(s.Field)));
                Entity(s.Entity2);
                object em = VF_entityManager.GetValue(s.Field);
                foreach (FieldInfo list in new[] { EM_Npcs, EM_Sparks })
                {
                    var l = (IList)list.GetValue(em);
                    Add(l.Count);
                    foreach (object e in l) Entity(EB_Entity.GetValue(e));
                }
            }
            object r = GS_Random.GetValue(null);
            if (RND_inext != null && RND_seeds != null && r.GetType() == typeof(Random))
            {
                int i = (int)RND_inext.GetValue(r);
                Add(i);
                Add(((int[])RND_seeds.GetValue(r))[i]);
            }
            return h;
        }

        private static string DescribeState()
        {
            State s = S;
            if (s == null) return "Fuera del mapa.";
            object em = VF_entityManager.GetValue(s.Field);
            return "P1 " + E_Pos.GetValue(P_Entity.GetValue(VF_player.GetValue(s.Field))) + ", P2 " + E_Pos.GetValue(s.Entity2) +
                ", NPCs " + ((IList)EM_Npcs.GetValue(em)).Count + ", llamas " + ((IList)EM_Sparks.GetValue(em)).Count + ".";
        }

        // ---------------- empezar la partida ----------------

        // El anfitrión eligió un save y ya cargó: le manda al amigo ese save y la configuración, y los dos entran al mapa.
        private static void LoadComplete_Prefix(object __instance)
        {
            NetPeer net = Online.Net;
            if (net == null || !net.Connected || Convert.ToInt32(WL_progressType.GetValue(__instance)) != 0) return;
            if (Convert.ToInt32(WL_err.GetValue(__instance)) != 0 || (bool)AccessTools.Property(TBGThread, "IsExceptionRaised").GetValue(WL_bgThread.GetValue(__instance), null)) return;
            Guard(() =>
            {
                _loadedPlayTime = (TimeSpan)PY_PlayTime.GetValue(SS_Party.GetValue(null));
                if (Online.As == Online.Role.Host)
                {
                    net.Ping(out double typical, out double worst);
                    int? slot = (int?)WL_slot.GetValue(__instance);
                    var info = new StartInfo
                    {
                        Epoch = (byte)(_epoch + 1), Seed = Guid.NewGuid().GetHashCode() & 0x7fffffff, Slot = slot ?? -1, Backup = (bool)WL_backup.GetValue(__instance),
                        Delay = Config.InputDelay > 0 ? Config.InputDelay : DelayFor(typical, worst),
                        Tether = Config.TetherDistance, P1 = string.Join("|", Config.P1Members), P2 = string.Join("|", Config.P2Members)
                    };
                    object user = SS_UserData.GetValue(null);
                    foreach (string n in SharedSettings) info.Settings[n] = (bool)F(user.GetType(), n).GetValue(user);
                    string dir = (string)SDM_saveDir.GetValue(null);
                    foreach (string file in Directory.GetFiles(dir))
                    {
                        string name = Path.GetFileName(file);
                        if (SaveFileName.IsMatch(name)) info.Saves.Add(new KeyValuePair<string, byte[]>(name, File.ReadAllBytes(file)));
                    }
                    if (info.Backup)
                    {
                        // El amigo no tiene el .backup: recibe ese contenido como si fuera el save.
                        string name = (slot.HasValue ? "save" + slot.Value : "autosave") + ".sav";
                        info.Saves.RemoveAll(k => k.Key == name);
                        info.Saves.Add(new KeyValuePair<string, byte[]>(name, File.ReadAllBytes(Path.Combine(dir, name + ".backup"))));
                    }
                    byte[] data = Pack(info);
                    net.SendBulk(data);
                    Apply(info);
                    Log.Write("Online: mando " + info.Saves.Count + " saves (" + data.Length / 1024 + " KB). Ping " + typical.ToString("0") + " ms, peor " + worst.ToString("0") + " ms.");
                }
                Online.Now = Online.Phase.Loading;
            });
        }

        // Demora que cubre el viaje de ida más la variación, en ticks de 1/60 s.
        internal static int DelayFor(double typicalRtt, double worstRtt) =>
            Math.Max(3, Math.Min(15, (int)Math.Ceiling((worstRtt / 2 + 0.25 * typicalRtt / 2 + 12) * 60 / 1000) + 1));

        private static void Apply(StartInfo i)
        {
            _epoch = i.Epoch;
            _seed = i.Seed;
            Online.Delay = i.Delay;
        }

        private static byte[] Pack(StartInfo i)
        {
            var ms = new MemoryStream();
            using (var w = new BinaryWriter(new GZipStream(ms, CompressionMode.Compress, true)))
            {
                w.Write(i.Epoch); w.Write(i.Delay); w.Write(i.Seed); w.Write(i.Slot); w.Write(i.Tether); w.Write(i.P1); w.Write(i.P2);
                w.Write(i.Settings.Count);
                foreach (var s in i.Settings) { w.Write(s.Key); w.Write(s.Value); }
                w.Write(i.Saves.Count);
                foreach (var s in i.Saves) { w.Write(s.Key); w.Write(s.Value.Length); w.Write(s.Value); }
            }
            return ms.ToArray();
        }

        private static StartInfo Unpack(byte[] data)
        {
            using (var r = new BinaryReader(new GZipStream(new MemoryStream(data), CompressionMode.Decompress)))
            {
                var i = new StartInfo { Epoch = r.ReadByte(), Delay = r.ReadInt32(), Seed = r.ReadInt32(), Slot = r.ReadInt32(), Tether = r.ReadSingle(), P1 = r.ReadString(), P2 = r.ReadString() };
                if (i.Delay < 1 || i.Delay > 60) throw new InvalidDataException("Demora inválida");
                for (int n = r.ReadInt32(); n > 0; n--) { string k = r.ReadString(); i.Settings[k] = r.ReadBoolean(); }
                for (int n = r.ReadInt32(); n > 0; n--)
                {
                    string name = r.ReadString();
                    int len = r.ReadInt32();
                    // Los nombres vienen de la otra PC: solo se aceptan archivos de save, sin carpetas.
                    if (!SaveFileName.IsMatch(name) || len < 0 || len > 64 * 1024 * 1024) throw new InvalidDataException("Save inválido: " + name);
                    byte[] b = r.ReadBytes(len);
                    if (b.Length != len) throw new EndOfStreamException();
                    i.Saves.Add(new KeyValuePair<string, byte[]>(name, b));
                }
                return i;
            }
        }

        // El amigo recibe la partida y la carga con la misma pantalla de "Cargar" del juego.
        private static void PollStart()
        {
            if (Online.As != Online.Role.Guest) return;
            byte[] data = Online.Net.TakeBulk();
            if (data != null)
            {
                try { _pendingStart = Unpack(data); }
                catch (Exception e) { Online.Notice = "The save from your friend could not be read."; Log.Write("Online: no pude leer la partida recibida:\n" + e); return; }
                Log.Write("Online: llegaron " + _pendingStart.Saves.Count + " saves (" + data.Length / 1024 + " KB).");
            }
            if (_pendingStart == null) return;
            object scenes = SS_SceneManager.GetValue(null);
            if (scenes == null || !(bool)LH_ContentLoaded.GetValue(null)) return;
            object title = SM_GetScene.Invoke(scenes, new object[] { "SceneTitle" });
            if (!Scene_State.GetValue(title).Equals(SceneActiveState)) { Online.Notice = "Your friend started. Go back to the title screen to join."; return; }

            StartInfo i = _pendingStart;
            _pendingStart = null;
            Apply(i);
            WriteGuestSaves(i);
            Config.SetShared(i.Tether, i.P1, i.P2);
            object user = SS_UserData.GetValue(null);
            if (_guestSettings == null)
            {
                _guestSettings = new Dictionary<string, bool>();
                foreach (string n in SharedSettings) _guestSettings[n] = (bool)F(user.GetType(), n).GetValue(user);
            }
            foreach (var s in i.Settings) if (Array.IndexOf(SharedSettings, s.Key) >= 0) F(user.GetType(), s.Key).SetValue(user, s.Value);

            object windows = Scene_WindowManager.GetValue(title);
            WM_HideAll.Invoke(windows, null);
            object load = WM_GetWindow.Invoke(windows, new object[] { "WindowLoad" });
            var headers = (IList)SDM_LoadAllHeaders.Invoke(null, null);
            int index = -1;
            for (int k = 0; k < headers.Count; k++)
                if ((((int?)F(headers[k].GetType(), "Slot").GetValue(headers[k])) ?? -1) == i.Slot) index = k;
            if (index < 0) { Online.Notice = "The save from your friend could not be read."; Log.Write("Online: el save " + i.Slot + " no está entre los recibidos."); return; }
            WL_Setup.Invoke(load, new object[] { headers });
            SetSelectedIndex(load, index);
            object press = NewInputState();
            ((bool[])IS_Input.GetValue(press))[IN_SELECT] = true;
            WL_UpdateInput.Invoke(load, new[] { press });
            Online.Notice = null;
        }

        private static void WriteGuestSaves(StartInfo i)
        {
            string dir = (string)SDM_saveDir.GetValue(null);
            // Copia de los saves del anfitrión, que se reemplaza entera en cada partida. Los saves del amigo están en otra carpeta.
            if (!dir.EndsWith(GUEST_SAVES)) throw new InvalidOperationException("Carpeta de saves inesperada: " + dir);
            Directory.CreateDirectory(dir);
            foreach (string f in Directory.GetFiles(dir, "*.sav*")) File.Delete(f);
            foreach (var s in i.Saves) File.WriteAllBytes(Path.Combine(dir, s.Key), s.Value);
        }

        private static void OnlineSetupAsync_Prefix(bool observerMode)
        {
            if (observerMode) { if (_inTick) _endAfterTick = true; }
            else if (Online.Now == Online.Phase.Loading) GS_Random.SetValue(null, new Random(_seed)); // los NPCs del mapa aparecen igual en las dos PCs
        }

        private static void OnlineSetup_Postfix(object __instance)
        {
            if (Online.Now == Online.Phase.Loading && !ObserverFields.TryGetValue(__instance, out _)) _beginAfterTick = true;
        }

        // ---------------- saves y configuración aparte ----------------

        // En modo online se usan carpetas propias: los saves de las partidas normales no se tocan.
        private static void SavesInitialize_Postfix()
        {
            try
            {
                string root = (string)GS_SavePath.GetValue(null);
                string normal = (string)SDM_saveDir.GetValue(null);
                string dir = root + (Online.As == Online.Role.Host ? HOST_SAVES : GUEST_SAVES);
                if (Online.As == Online.Role.Host && !Directory.Exists(dir) && Directory.Exists(normal))
                {
                    Directory.CreateDirectory(dir);
                    int n = 0;
                    foreach (string f in Directory.GetFiles(normal, "*.sav*")) { File.Copy(f, Path.Combine(dir, Path.GetFileName(f)), false); n++; }
                    Log.Write("Online: copié " + n + " archivos de save a " + HOST_SAVES);
                }
                Directory.CreateDirectory(dir);
                SDM_saveDir.SetValue(null, dir);
            }
            catch (Exception e)
            {
                // Sin carpeta aparte no se sigue: escribiría sobre los saves normales.
                Log.Write("Online: no pude preparar la carpeta de saves:\n" + e);
                throw;
            }
        }

        // Los ajustes que prestó el anfitrión no se guardan en la configuración del amigo.
        private static void SaveUserData_Prefix(object __instance, out Dictionary<string, bool> __state)
        {
            __state = null;
            if (_guestSettings == null) return;
            __state = new Dictionary<string, bool>();
            foreach (var s in _guestSettings)
            {
                FieldInfo f = F(__instance.GetType(), s.Key);
                __state[s.Key] = (bool)f.GetValue(__instance);
                f.SetValue(__instance, s.Value);
            }
        }

        private static void SaveUserData_Postfix(object __instance, Dictionary<string, bool> __state)
        {
            if (__state != null) foreach (var s in __state) F(__instance.GetType(), s.Key).SetValue(__instance, s.Value);
        }

        // ---------------- cartel de estado ----------------

        private static string OnlineLabel()
        {
            if (Online.As == Online.Role.Off) return null;
            if (Online.Notice != null) return Online.Notice;
            NetPeer net = Online.Net;
            if (net == null) return null;
            if (Online.Running) return _stallSince != 0 && unchecked(Environment.TickCount - _stallSince) > 700 ? "Waiting for your friend..." : null;
            if (Online.Now == Online.Phase.Loading) return "Starting...";
            if (Online.As == Online.Role.Host) return net.Connected ? "Friend connected. Load a save to start." : "Waiting for your friend to join...";
            return net.Connected ? (net.Receiving ? "Receiving the save..." : "Connected. Your friend picks the save.") : "Connecting...";
        }
    }
}
