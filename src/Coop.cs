using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

namespace CrystalCoop
{
    // Co-op local simple: un segundo Player que camina, salta y nada en el mapa
    // con su propio mando. Usa la cámara del P1. No interactúa con NPCs ni combates.
    internal static partial class Coop
    {
        private const int INPUT_MENU = 6; // InputType.Menu: Start (Escape) abre el menú; el otro botón (Y, C) trae al P2 al lado del P1

        private class State
        {
            public object Field;      // VoxelField
            public object World;      // VoxelWorld
            public object Player2;    // Player
            public object Entity2;    // PhysicsEntity del P2
            public object Engine2;    // PhysicsEngine propio del P2 (solo colisión con el terreno)
            public bool NeedsWarp = true;
            public bool InputThisFrame;
            public bool PrevWarpButton;
            public int LastUpdateTick;
            public Vector3 PrevP1Pos;
            public bool HasPrevP1Pos;
            public int NpcMount;      // montura que un NPC le dio al P1 (0 = ninguna)
            public bool OnNpcMount;   // el P2 está usando esa montura
            public bool[] PrevMountButtons = new bool[MountFamilies.Length];
            public object Mesh2;      // MeshMountedActor propio del P2
            public bool FieldFree;    // el último frame el P1 podía caminar (sin diálogos, menús ni eventos)
        }

        private static State S;
        private static readonly ConditionalWeakTable<object, object> ObserverFields = new ConditionalWeakTable<object, object>();
        private static bool _errorLogged;

        // ---- reflexión ----
        private static Type TVoxelField, TPlayer, TPhysicsEngine, TPhysicsEntity, TInputManager, TInputState, TInputDevice, TXInput, TSangServices, TPoint3, TVoxelWorld;
        private static FieldInfo VF_player, VF_world, VF_physicsEngine, VF_camera, VF_entityManager, VF_eap, VF_indoorLevel, VF_indoorPosY, VF_cameraRotation;
        private static FieldInfo P_Entity, P_member, P_sMountType, P_sIsRiding;
        private static ConstructorInfo P_ctor, PE_ctor;
        private static MethodInfo P_Setup, P_UpdateInput, P_ClearInput, P_Update, P_UpdateAutoJump, P_Render, P_RenderShadow;
        private static MethodInfo PE_SetPlayer, PE_UpdateTick;
        private static FieldInfo E_Pos, E_Coord, E_Facing, E_IsPaused, E_IsInControl, E_IsInWorldBuffer, E_LastSafePos;
        private static MethodInfo E_UpdatePosPrev, E_MoveTo;
        private static FieldInfo IM_deviceList, IM_Player1, IM_BLANK, IM_exclusive;
        private static MethodInfo IS_Clear, IS_Apply;
        private static FieldInfo IS_Device, IS_Input, ID_InputState, XI_playerIndex;
        private static FieldInfo SS_FieldState, SS_Party, FS_IsPaused, Party_Members, BM_IsPresent;
        private static PropertyInfo BM_IsAlive, EAP_IsBusy, EAP_IsEverythingPaused;
        private static MethodInfo G_SpriteBatchBegin, Fonts_Draw;
        private static FieldInfo G_SpriteBatch, G_ResHeight;
        private static object FontSmall;
        private static FieldInfo E_IsDrowning, E_IsBurning, E_IsSpiked, E_IsGrounded, E_IsWet;
        private static MethodInfo Audio_PlayEffect;
        private static object CueDrown, CueBurn, CueSpike;


        public static void Install(Assembly game)
        {
            Type T(string n) => game.GetType(n, true);
            TVoxelField = T("Sang.Field.VoxelField");
            TPlayer = T("Sang.Field.Player");
            TPhysicsEngine = T("Sang.Field.PhysicsEngine");
            TPhysicsEntity = T("Sang.Field.PhysicsEntity");
            TInputManager = T("Sang.Input.InputManager");
            TInputState = T("Sang.Input.InputState");
            TInputDevice = T("Sang.Input.InputDevice");
            TXInput = T("Sang.Input.InputDeviceXInput");
            TSangServices = T("Sang.SangServices");
            TPoint3 = T("Sang.Common.Point3");
            TVoxelWorld = T("Sang.Voxel.VoxelWorld");
            Type tEap = T("Sang.Field.EntityAction.EntityActionProcessor");
            Type tFieldState = T("Sang.Field.FieldState");
            Type tParty = T("Sang.PartyData.Party");
            Type tBattlerBase = T("Sang.Battle.BattlerBase");
            Type tCamera = T("Sang.Gfx.Camera");
            Type tEntityManager = T("Sang.Field.Entity.EntityManager");

            VF_player = F(TVoxelField, "_player");
            VF_world = F(TVoxelField, "_world");
            VF_physicsEngine = F(TVoxelField, "_physicsEngine");
            VF_camera = F(TVoxelField, "_camera");
            VF_entityManager = F(TVoxelField, "_entityManager");
            VF_eap = F(TVoxelField, "_entityActionProcessor");
            VF_indoorLevel = F(TVoxelField, "_indoorLevel");
            VF_indoorPosY = F(TVoxelField, "_indoorPosY");
            VF_cameraRotation = F(TVoxelField, "_cameraRotation");

            P_Entity = F(TPlayer, "Entity");
            P_member = F(TPlayer, "_member");
            P_sMountType = F(TPlayer, "MountType");
            P_sIsRiding = F(TPlayer, "IsRidingMyQuintar");
            P_ctor = AccessTools.Constructor(TPlayer, new[] { TVoxelWorld }) ?? throw Missing("Player(VoxelWorld)");
            P_Setup = M(TPlayer, "Setup", TPoint3);
            P_UpdateInput = M(TPlayer, "UpdateInput", TInputState, typeof(float), typeof(Matrix).MakeByRefType());
            P_ClearInput = M(TPlayer, "ClearInput");
            P_Update = M(TPlayer, "Update");
            P_UpdateAutoJump = M(TPlayer, "UpdateAutoJump", TPhysicsEngine, typeof(bool));
            P_Render = M(TPlayer, "Render", tCamera, TVoxelWorld);
            P_RenderShadow = M(TPlayer, "RenderShadow", tCamera, TVoxelWorld, tEntityManager);

            PE_ctor = AccessTools.Constructor(TPhysicsEngine, Type.EmptyTypes) ?? throw Missing("PhysicsEngine()");
            PE_SetPlayer = M(TPhysicsEngine, "SetPlayer", TPhysicsEntity);
            PE_UpdateTick = M(TPhysicsEngine, "UpdateTick", typeof(int), typeof(float));

            E_Pos = F(TPhysicsEntity, "Pos");
            E_Coord = F(TPhysicsEntity, "Coord");
            E_Facing = F(TPhysicsEntity, "Facing");
            E_IsPaused = F(TPhysicsEntity, "IsPaused");
            E_IsInControl = F(TPhysicsEntity, "IsInControl");
            E_IsInWorldBuffer = F(TPhysicsEntity, "IsInWorldBuffer");
            E_LastSafePos = F(TPhysicsEntity, "LastSafePos");
            E_UpdatePosPrev = M(TPhysicsEntity, "UpdatePosPrev");
            E_MoveTo = M(TPhysicsEntity, "MoveTo", typeof(Vector3), E_Facing.FieldType);

            IM_deviceList = F(TInputManager, "_inputDeviceList");
            IM_Player1 = F(TInputManager, "Player1");
            IM_BLANK = F(TInputManager, "BLANK");
            IM_exclusive = F(TInputManager, "_isExclusiveInputDeviceEnabled");
            IS_Clear = M(TInputState, "Clear");
            IS_Apply = M(TInputState, "Apply", TInputState);
            IS_Device = F(TInputState, "Device");
            IS_Input = F(TInputState, "Input");
            ID_InputState = F(TInputDevice, "InputState");
            XI_playerIndex = F(TXInput, "_playerIndex");

            SS_FieldState = F(TSangServices, "FieldState");
            SS_Party = F(TSangServices, "Party");
            FS_IsPaused = F(tFieldState, "IsPaused");
            Party_Members = F(tParty, "Members");
            BM_IsPresent = F(tBattlerBase, "IsPresent");
            BM_IsAlive = AccessTools.Property(tBattlerBase, "IsAlive") ?? throw Missing("BattlerBase.IsAlive");
            EAP_IsBusy = AccessTools.Property(tEap, "IsBusy") ?? throw Missing("EntityActionProcessor.IsBusy");
            EAP_IsEverythingPaused = AccessTools.Property(tEap, "IsEverythingPaused") ?? throw Missing("EntityActionProcessor.IsEverythingPaused");

            Type tGraphics = T("Sang.Gfx.Graphics");
            Type tFonts = T("Sang.Gfx.Fonts");
            Type tFontType = T("Sang.Gfx.FontType");
            G_SpriteBatchBegin = M(tGraphics, "SpriteBatchBegin");
            G_SpriteBatch = F(tGraphics, "SpriteBatch");
            G_ResHeight = F(tGraphics, "INTERNAL_RES_HEIGHT");
            Fonts_Draw = M(tFonts, "Draw", tFontType, typeof(string), typeof(Vector2), typeof(Color));
            FontSmall = Enum.Parse(tFontType, "StandardSmall");

            E_IsDrowning = F(TPhysicsEntity, "IsDrowning");
            E_IsBurning = F(TPhysicsEntity, "IsBurning");
            E_IsSpiked = F(TPhysicsEntity, "IsSpiked");
            E_IsGrounded = F(TPhysicsEntity, "IsGrounded");
            E_IsWet = F(TPhysicsEntity, "IsWet");
            Type tCue = T("Sang.Audio.EffectCue");
            Audio_PlayEffect = M(T("Sang.Audio.AudioManager"), "PlayEffect", tCue);
            CueDrown = Enum.Parse(tCue, "FieldHazardDrown");
            CueBurn = Enum.Parse(tCue, "FieldHazardBurn");
            CueSpike = Enum.Parse(tCue, "FieldHazardSpike");

            var h = new Harmony("crystalcoop");
            Post(h, M(TVoxelField, "SetupAsync", typeof(int?), typeof(Nullable<>).MakeGenericType(TPoint3), typeof(bool), typeof(bool)), nameof(SetupAsync_Postfix));
            h.Patch(M(TVoxelField, "UpdateInput", TInputState), prefix: HM(nameof(UpdateInput_Prefix)), postfix: HM(nameof(UpdateInput_Postfix)));
            Post(h, M(TVoxelField, "Update"), nameof(Update_Postfix));
            Post(h, M(TVoxelField, "RenderEntityBillboards"), nameof(RenderBillboards_Postfix));
            Post(h, M(TVoxelField, "RenderEntityShadows"), nameof(RenderShadows_Postfix));
            InstallInteract(game, h);
            InstallScreen(game, h);
            InstallMounts(game, h);
            InstallPredict(game, h);
            InstallOnline(game, h);
            h.Patch(M(TInputManager, "RefreshState", TInputState, typeof(bool)),
                prefix: new HarmonyMethod(typeof(Coop).GetMethod(nameof(RefreshState_Prefix), BindingFlags.Static | BindingFlags.NonPublic)));
        }

        // ---------------- parches ----------------

        private static void SetupAsync_Postfix(object __instance, bool observerMode)
        {
            // El título reutiliza el mismo VoxelField que el juego (en modo observador),
            // así que la marca se actualiza en cada SetupAsync.
            ObserverFields.Remove(__instance);
            if (observerMode)
            {
                ObserverFields.Add(__instance, null);
                S = null; // volvimos al título: no hay co-op hasta cargar una partida
            }
            Log.Write("VoxelField.SetupAsync observerMode=" + observerMode);
            if (S != null && S.Field == __instance) S.NeedsWarp = true;
        }

        // Start en el control del P2 abre el menú de pausa, como si lo apretara el P1.
        private static void UpdateInput_Prefix(object __instance, object inputState)
        {
            State s = S;
            if (s == null || s.Field != __instance) return;
            Guard(() =>
            {
                if (inputState == IM_BLANK.GetValue(null)) return;
                object dev = ResolveP2Device();
                if (dev != null && In(ID_InputState.GetValue(dev), INPUT_MENU) && StartDown(dev))
                    ((bool[])IS_Input.GetValue(inputState))[INPUT_MENU] = true;
            });
        }

        private static bool StartDown(object dev) =>
            IsVirtual(dev) ? (FrameOf(dev).Bits & Frame.StartDown) != 0
            : TXInput.IsInstanceOfType(dev)
                ? ((GamePadState)XI_currentState.GetValue(dev)).IsButtonDown(Buttons.Start)
                : ((KeyboardState)KB_currentState.GetValue(dev)).IsKeyDown(Keys.Escape);

        private static void UpdateInput_Postfix(object __instance, object inputState)
        {
            State s = S;
            if (s == null || s.Field != __instance) return;
            Guard(() =>
            {
                object eap = VF_eap.GetValue(__instance);
                // Si el juego no le pasa input al campo (diálogo, menú, tienda), el P2 tampoco camina:
                // su control está manejando la interfaz junto con el del P1.
                bool blocked = inputState == IM_BLANK.GetValue(null);
                bool busy = (bool)EAP_IsBusy.GetValue(eap) || blocked;
                s.FieldFree = !busy;
                object p2State = GetP2InputState();
                object state = (busy || p2State == null) ? IM_BLANK.GetValue(null) : p2State;

                object[] args = { state, (float)VF_cameraRotation.GetValue(__instance), Matrix.Identity };
                P_UpdateInput.Invoke(s.Player2, args);
                E_IsInControl.SetValue(s.Entity2, !busy);

                bool warp = p2State != null && In(p2State, INPUT_MENU) && !StartDown(ResolveP2Device());
                if (warp && !s.PrevWarpButton && !busy) s.NeedsWarp = true;
                s.PrevWarpButton = warp;
                UpdateMountButtons(s, p2State, busy);
                s.InputThisFrame = true;
            });
        }

        private static void Update_Postfix(object __instance)
        {
            if (ObserverFields.TryGetValue(__instance, out _)) return;
            Guard(() =>
            {
                object world = VF_world.GetValue(__instance);
                object p1 = VF_player.GetValue(__instance);
                if (world == null || p1 == null) return;
                object p1e = P_Entity.GetValue(p1);
                if (!(bool)E_IsInWorldBuffer.GetValue(p1e)) return;

                if (S == null || S.Field != __instance || S.World != world) Create(__instance, world, p1e);
                State s = S;
                s.LastUpdateTick = GameClock;

                CheckNpcMount(s, p1);

                Vector3 pos1 = (Vector3)E_Pos.GetValue(p1e);
                // Si el P1 se movió de golpe (puerta a otra habitación, teletransporte,
                // vuelta al mundo), el P2 va con él.
                if (s.HasPrevP1Pos && Vector3.DistanceSquared(pos1, s.PrevP1Pos) > 9f)
                {
                    s.NeedsWarp = true;
                    Log.Write("El P1 se teletransportó, el P2 lo sigue.");
                }
                s.PrevP1Pos = pos1;
                s.HasPrevP1Pos = true;
                Vector3 pos2 = (Vector3)E_Pos.GetValue(s.Entity2);
                float dx = pos1.X - pos2.X, dz = pos1.Z - pos2.Z, dy = pos1.Y - pos2.Y;
                float t = Config.TetherDistance;
                if (s.NeedsWarp || !(bool)E_IsInWorldBuffer.GetValue(s.Entity2) || dx * dx + dz * dz > t * t || Math.Abs(dy) > t)
                {
                    WarpToP1(s, p1e);
                }

                if (!s.InputThisFrame) P_ClearInput.Invoke(s.Player2, null);
                s.InputThisFrame = false;

                SetP2Appearance(s, p1);

                bool fieldPaused = (bool)FS_IsPaused.GetValue(SS_FieldState.GetValue(null));
                object eap = VF_eap.GetValue(__instance);
                bool everythingPaused = (bool)EAP_IsEverythingPaused.GetValue(eap);
                E_IsPaused.SetValue(s.Entity2, everythingPaused);
                if (!fieldPaused && !everythingPaused)
                {
                    bool busy = (bool)EAP_IsBusy.GetValue(eap);
                    P_UpdateAutoJump.Invoke(s.Player2, new object[] { s.Engine2, busy });
                    P_Update.Invoke(s.Player2, null);
                    PE_UpdateTick.Invoke(s.Engine2, new object[] { VF_indoorLevel.GetValue(__instance), VF_indoorPosY.GetValue(__instance) });
                    CheckHazard(s, p1e);
                }
                else
                {
                    E_UpdatePosPrev.Invoke(s.Entity2, null);
                }
            });
        }

        private static void RenderBillboards_Postfix(object __instance)
        {
            State s = S;
            if (s == null || s.Field != __instance) return;
            Guard(() =>
            {
                if ((bool)E_IsInWorldBuffer.GetValue(s.Entity2))
                    WithP2Mesh(s, () => P_Render.Invoke(s.Player2, new[] { VF_camera.GetValue(__instance), s.World }));
            });
        }

        private static void RenderShadows_Postfix(object __instance)
        {
            State s = S;
            if (s == null || s.Field != __instance) return;
            Guard(() =>
            {
                if ((bool)E_IsInWorldBuffer.GetValue(s.Entity2))
                    P_RenderShadow.Invoke(s.Player2, new[] { VF_camera.GetValue(__instance), s.World, VF_entityManager.GetValue(__instance) });
            });
        }

        // ---------------- lógica del P2 ----------------

        private static void Create(object field, object world, object p1e)
        {
            var s = new State { Field = field, World = world };
            s.Player2 = P_ctor.Invoke(new[] { world });
            s.Entity2 = P_Entity.GetValue(s.Player2);

            // Player.Setup toca dos campos estáticos (montura del P1). Los guardamos y restauramos.
            object mount = P_sMountType.GetValue(null);
            object riding = P_sIsRiding.GetValue(null);
            try
            {
                P_Setup.Invoke(s.Player2, new[] { E_Coord.GetValue(p1e) });
            }
            finally
            {
                P_sMountType.SetValue(null, mount);
                P_sIsRiding.SetValue(null, riding);
            }

            s.Engine2 = PE_ctor.Invoke(null);
            PE_SetPlayer.Invoke(s.Engine2, new[] { s.Entity2 });
            ShareStaticColliders(VF_physicsEngine.GetValue(field), s.Engine2);
            s.NeedsWarp = true;
            S = s;
            Log.Write("Player 2 creado.");
        }

        // Igual que el P1 al caer en agua, lava o pinchos: suena el efecto del juego,
        // pero en vez de volver a su último punto seguro, el P2 aparece al lado del P1.
        private static void CheckHazard(State s, object p1e)
        {
            object cue = null;
            if ((bool)E_IsSpiked.GetValue(s.Entity2)) cue = CueSpike;
            else if ((bool)E_IsBurning.GetValue(s.Entity2)) cue = CueBurn;
            else if ((bool)E_IsDrowning.GetValue(s.Entity2)) cue = CueDrown;
            if (cue == null) return;
            Audio_PlayEffect.Invoke(null, new[] { cue });
            Log.Write("P2 cayó en un peligro (" + cue + "), vuelve al lado del P1.");
            WarpToP1(s, p1e);
        }

        private static void WarpToP1(State s, object p1e)
        {
            // Si el P1 está en el aire o en el agua, usamos su último punto seguro.
            bool p1Safe = (bool)E_IsGrounded.GetValue(p1e) && !(bool)E_IsWet.GetValue(p1e) || CanJoinP1(s, p1e);
            Vector3 pos1 = p1Safe ? (Vector3)E_Pos.GetValue(p1e) : (Vector3)E_LastSafePos.GetValue(p1e);
            E_MoveTo.Invoke(s.Entity2, new[] { (object)pos1, E_Facing.GetValue(p1e) });
            E_LastSafePos.SetValue(s.Entity2, pos1);
            s.NeedsWarp = false;
        }

        // ---------------- utilidades ----------------

        private static void Guard(Action a)
        {
            try { a(); }
            catch (Exception e) { LogOnce(e); }
        }

        private static void LogOnce(Exception e)
        {
            if (_errorLogged) return;
            _errorLogged = true;
            Log.Write("Error en el co-op (se registra solo el primero):\n" + (e is TargetInvocationException t && t.InnerException != null ? t.InnerException : e));
        }

        private static void Post(Harmony h, MethodInfo original, string postfix)
        {
            h.Patch(original, postfix: new HarmonyMethod(typeof(Coop).GetMethod(postfix, BindingFlags.Static | BindingFlags.NonPublic)));
        }

        private static FieldInfo F(Type t, string name) => AccessTools.Field(t, name) ?? throw Missing(t.Name + "." + name);

        private static MethodInfo M(Type t, string name, params Type[] args) =>
            AccessTools.Method(t, name, args) ?? throw Missing(t.Name + "." + name);

        private static Exception Missing(string what) =>
            new MissingMemberException("No encontré " + what + " en el juego. ¿Se actualizó Crystal Project?");
    }
}
