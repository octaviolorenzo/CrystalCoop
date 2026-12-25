using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace CrystalCoop
{
    // Pantalla "Co-op" dentro del menú de pausa del juego, reparto del grupo entre P1 y P2,
    // control de cada jugador, y en combate: el input del menú de comandos va al jugador
    // dueño del personaje que está eligiendo su acción.
    internal static partial class Coop
    {
        private const int IN_UP = 0, IN_DOWN = 1, IN_LEFT = 2, IN_RIGHT = 3, IN_SELECT = 4, IN_BACK = 5, IN_PAGE_LEFT = 8, IN_PAGE_RIGHT = 9;
        private const string COOP_LABEL = "Co-op";
        private static readonly string[] P1ControlOptions = { "auto", "teclado", "1", "2", "3", "4" };
        private static readonly string[] P2ControlOptions = { "auto", "teclado", "1", "2", "3", "4", "ninguno" };

        private static Type TKeyboardDevice, TWindowBase, TMenu, TMenuItemHeader, TWindowFieldMenu, TWindowMemberSelect;
        private static FieldInfo G_Pixel, G_ResWidth, LH_ContentLoaded, BB_Name, BB_Turn, BB_Stats, Stats_Special, Turn_State;
        private static FieldInfo WB_State, WB_x, WB_y, WB_width, WB_visibility, WB_Menu, Menu_Skin, Menu_Items, Skin_LineHeight, Skin_LineSpacing, MIB_OffsetY;
        private static FieldInfo WFM_memberSelect, WFM_commandSelect, SS_SceneManager, Scene_State, Scene_WindowManager;
        private static PropertyInfo Menu_SelectedIndex;
        private static MethodInfo WB_SetLink2, WB_Setup, WFM_SetIsFaded, SM_GetScene, WM_GetWindow;
        private static FieldInfo CW_WinSkins, CW_MenuSkins, CW_AnimOffset, Menu_animFrame, MIB_IsSelectable;
        private static MethodInfo WinSkin_Draw, MenuSkin_Draw, Cache_Texture;
        private static object FontStandard, WS_Visible, WS_Input, WS_Inactive, SceneInactive, TurnInputInProgress, LabelNone;
        private static Texture2D _cursorTex;
        private static object CueSelect, CueMove, CueBack;

        // El juego crea el menú de pausa más de una vez (título y partida): guardamos todas las opciones creadas.
        private static readonly List<object> _coopItems = new List<object>();
        private static object _fieldMenu;       // WindowFieldMenu
        private static object _memberSelect;    // WindowMemberSelect (tarjetas del grupo)
        private static bool _coopScreen;        // pantalla de co-op abierta
        private static int _savedIndexShift = -1;
        private static int _ctrlRow = -1;       // -1: en las tarjetas; 0: interruptor de co-op; 1/2: control del P1/P2
        private static object _battleMember;    // personaje que está eligiendo acción en combate
        private static string _lastP2Label;
        private static int _drawErrors;

        private static void InstallScreen(Assembly game, Harmony h)
        {
            Type T(string n) => game.GetType(n, true);
            TKeyboardDevice = T("Sang.Input.InputDeviceKeyboard");
            TWindowBase = T("Sang.Window.WindowBase");
            TMenu = T("Sang.Window.Menu");
            TMenuItemHeader = T("Sang.Window.Shared.MenuItemHeader");
            TWindowFieldMenu = T("Sang.Window.Field.Menu.WindowFieldMenu");
            TWindowMemberSelect = T("Sang.Window.Field.Menu.WindowMemberSelect");
            Type tGraphics = T("Sang.Gfx.Graphics");
            Type tFontType = T("Sang.Gfx.FontType");
            Type tBattlerBase = T("Sang.Battle.BattlerBase");
            Type tTurn = T("Sang.Battle.Turn");
            Type tWindowState = T("Sang.Window.WindowState");
            Type tMenuSkin = T("Sang.Window.MenuSkin");
            Type tSceneBase = T("Sang.Scene.SceneBase");
            Type tSceneManager = T("Sang.Scene.SceneManager");
            Type tInputType = T("Sang.Input.InputType");
            Type tCue = T("Sang.Audio.EffectCue");

            G_Pixel = F(tGraphics, "Pixel");
            G_ResWidth = F(tGraphics, "INTERNAL_RES_WIDTH");
            LH_ContentLoaded = F(T("Sang.Common.LoadingHelper"), "ContentLoaded");
            BB_Name = F(tBattlerBase, "Name");
            BB_Turn = F(tBattlerBase, "Turn");
            BB_Stats = F(tBattlerBase, "Stats");
            Stats_Special = F(T("Sang.Battle.BattlerStats"), "AppearanceSpecialOverride");
            Turn_State = F(tTurn, "State");
            WB_State = F(TWindowBase, "State");
            WB_x = F(TWindowBase, "_x");
            WB_y = F(TWindowBase, "_y");
            WB_width = F(TWindowBase, "_width");
            WB_visibility = F(TWindowBase, "_visibility");
            WB_Menu = F(TWindowBase, "Menu");
            WB_SetLink2 = M(TWindowBase, "SetLink", TWindowBase, TWindowBase);
            WB_Setup = M(TWindowBase, "Setup");
            Menu_Skin = F(TMenu, "Skin");
            Menu_Items = F(TMenu, "Items");
            Menu_SelectedIndex = AccessTools.Property(TMenu, "SelectedIndex") ?? throw Missing("Menu.SelectedIndex");
            Skin_LineHeight = F(tMenuSkin, "LineHeight");
            Skin_LineSpacing = F(tMenuSkin, "LineSpacing");
            MIB_OffsetY = F(T("Sang.Window.MenuItemBase"), "OffsetY");
            WFM_memberSelect = F(TWindowFieldMenu, "_windowMemberSelect");
            WFM_commandSelect = F(TWindowFieldMenu, "_windowCommandSelect");
            WFM_SetIsFaded = M(TWindowFieldMenu, "SetIsFaded");
            SS_SceneManager = F(TSangServices, "SceneManager");
            SM_GetScene = M(tSceneManager, "GetScene", typeof(string));
            Scene_State = F(tSceneBase, "State");
            Scene_WindowManager = F(tSceneBase, "WindowManager");
            WM_GetWindow = M(Scene_WindowManager.FieldType, "GetWindow", typeof(string));
            Type tCWindow = T("Sang.Window.CWindow");
            CW_WinSkins = F(tCWindow, "WIN_SKINS");
            CW_MenuSkins = F(tCWindow, "MENU_SKINS");
            CW_AnimOffset = F(tCWindow, "MENU_ANIM_OFFSET");
            Menu_animFrame = F(TMenu, "_animFrame");
            MIB_IsSelectable = F(T("Sang.Window.MenuItemBase"), "IsSelectable");
            Type tLabel = T("Sang.Window.MenuLabelType");
            WinSkin_Draw = M(T("Sang.Window.WindowSkin"), "Draw", typeof(Vector2), typeof(int), typeof(int), typeof(float));
            MenuSkin_Draw = M(tMenuSkin, "Draw", typeof(Vector2), typeof(int), tLabel, typeof(int), typeof(float));
            Cache_Texture = M(T("Sang.Gfx.Cache"), "Texture", typeof(string));
            LabelNone = Enum.ToObject(tLabel, 0);

            FontStandard = Enum.Parse(tFontType, "Standard");
            WS_Visible = Enum.Parse(tWindowState, "Visible");
            WS_Input = Enum.Parse(tWindowState, "Input");
            WS_Inactive = Enum.ToObject(tWindowState, 0);
            SceneInactive = Enum.Parse(T("Sang.Scene.SceneState"), "Inactive");
            TurnInputInProgress = Enum.Parse(T("Sang.Battle.Enums.TurnState"), "InputIsInProgress");
            CueSelect = Enum.Parse(tCue, "UICursorSelect");
            CueMove = Enum.Parse(tCue, "UICursorMove");
            CueBack = Enum.Parse(tCue, "UICursorBack");

            // Menú de pausa: agregar "Co-op" antes de Guardar
            h.Patch(AccessTools.Constructor(TWindowFieldMenu, Type.EmptyTypes) ?? throw Missing("WindowFieldMenu()"),
                postfix: HM(nameof(FieldMenuCtor_Postfix)));
            h.Patch(M(TWindowFieldMenu, "UpdateInput", TInputState),
                prefix: HM(nameof(FieldMenuUpdateInput_Prefix)), postfix: HM(nameof(FieldMenuUpdateInput_Postfix)));
            h.Patch(M(TWindowMemberSelect, "UpdateInput", TInputState), prefix: HM(nameof(MemberSelectUpdateInput_Prefix)));
            h.Patch(M(TWindowMemberSelect, "Close"), postfix: HM(nameof(MemberSelectClose_Postfix)));
            // Mientras el cursor está en los controles, las tarjetas se dibujan sin cursor ni resaltado
            h.Patch(M(TWindowBase, "Update"), prefix: HM(nameof(WindowUpdate_Prefix)), postfix: HM(nameof(WindowUpdate_Postfix)));
            // Los controles reemplazan a Oro/Región/Hogar mientras la pantalla de co-op está abierta
            h.Patch(M(T("Sang.Window.Field.Menu.WindowPartySummary"), "Draw"), prefix: HM(nameof(PartySummaryDraw_Prefix)));
            // Combate: quién está eligiendo acción
            Type tBattleCommand = T("Sang.Window.Battle.Command.WindowBattleCommand");
            h.Patch(M(tBattleCommand, "Setup", T("Sang.Battle.BattlerMember")), postfix: HM(nameof(BattleCommandSetup_Postfix)));
            // Personaje en el mapa del P1, y dibujo
            Post(h, M(TPlayer, "RefreshVisibleMember"), nameof(RefreshVisibleMember_Postfix));
            Post(h, M(tSceneManager, "Draw"), nameof(SceneManagerDraw_Postfix));
        }

        private static HarmonyMethod HM(string name) =>
            new HarmonyMethod(typeof(Coop).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic));

        private static IList MenuItems(object window) => (IList)Menu_Items.GetValue(WB_Menu.GetValue(window));
        private static int SelectedIndex(object window) => (int)Menu_SelectedIndex.GetValue(WB_Menu.GetValue(window));
        private static void SetSelectedIndex(object window, int i) => Menu_SelectedIndex.SetValue(WB_Menu.GetValue(window), i);
        private static void Sound(object cue) { try { Audio_PlayEffect.Invoke(null, new[] { cue }); } catch { } }
        private static bool In(object inputState, int i) => ((bool[])IS_Input.GetValue(inputState))[i];

        // ---------------- reparto del grupo ----------------

        private static Array PartyMembers()
        {
            object party = SS_Party.GetValue(null);
            return party == null ? null : (Array)Party_Members.GetValue(party);
        }

        private static string NameOf(object member) => member == null ? null : BB_Name.GetValue(member) as string;

        private static int SlotOf(object member)
        {
            Array members = PartyMembers();
            if (members == null) return -1;
            for (int i = 0; i < members.Length; i++) if (members.GetValue(i) == member) return i;
            return -1;
        }

        // 1 o 2. Por nombre si está en el .ini; si no, posiciones 1 y 3 son del P1 y 2 y 4 del P2.
        private static int OwnerOf(object member)
        {
            string name = NameOf(member);
            if (name != null)
            {
                if (Config.P2Members.Contains(name)) return 2;
                if (Config.P1Members.Contains(name)) return 1;
            }
            int slot = SlotOf(member);
            return slot >= 0 && slot % 2 == 1 ? 2 : 1;
        }

        private static void SetOwner(object member, int owner)
        {
            string name = NameOf(member);
            if (string.IsNullOrEmpty(name)) return;
            Config.P1Members.Remove(name);
            Config.P2Members.Remove(name);
            (owner == 2 ? Config.P2Members : Config.P1Members).Add(name);
            Config.Save();
            RefreshP1Appearance();
        }

        private static bool Present(object m) => m != null && (bool)BM_IsPresent.GetValue(m);

        // En el mapa cada jugador muestra su primer personaje según el orden del grupo (vivo si hay).
        // Como en el juego, uno vivo con un ítem que transforma (Tuxedo: pingüino) tiene prioridad, pero solo entre los suyos.
        private static object MapMemberOf(int player, object exclude = null)
        {
            Array members = PartyMembers();
            if (members == null) return null;
            foreach (object m in members)
                if (Present(m) && m != exclude && OwnerOf(m) == player && Alive(m) && SpecialAppearance(m) > 0) return m;
            foreach (object m in members)
                if (Present(m) && m != exclude && OwnerOf(m) == player && Alive(m)) return m;
            foreach (object m in members)
                if (Present(m) && m != exclude && OwnerOf(m) == player) return m;
            return null;
        }

        private static bool Alive(object m) => (bool)BM_IsAlive.GetValue(m);

        // Para un jugador sin personajes propios: uno del otro que no se esté mostrando, mejor si no está transformado.
        private static object BorrowedMember(object shown)
        {
            Array members = PartyMembers();
            if (members == null) return null;
            foreach (object m in members)
                if (Present(m) && m != shown && Alive(m) && SpecialAppearance(m) == 0) return m;
            foreach (object m in members)
                if (Present(m) && m != shown && Alive(m)) return m;
            return null;
        }

        // 0 = normal; 1 = pingüino, 2 = quintar (los únicos que dibuja el juego).
        private static int SpecialAppearance(object member)
        {
            object stats = BB_Stats.GetValue(member);
            return stats == null ? 0 : (int)Stats_Special.GetValue(stats);
        }

        // El juego muestra al primer transformado de todo el grupo, sea de quien sea: acá el P1 vuelve a mostrar uno suyo.
        private static void RefreshVisibleMember_Postfix(object __instance)
        {
            if (!Config.CoopOn) return;
            State s = S;
            if (s != null && s.Player2 == __instance) return;
            try
            {
                object chosen = MapMemberOf(1) ?? BorrowedMember(MapMemberOf(2));
                if (chosen != null) P_member.SetValue(__instance, chosen);
            }
            catch (Exception e) { LogOnce(e); }
        }

        private static void SetP2Appearance(State s, object p1)
        {
            object shown = P_member.GetValue(p1);
            object pick = MapMemberOf(2, shown) ?? BorrowedMember(shown) ?? shown ?? PartyMembers().GetValue(0);
            P_member.SetValue(s.Player2, pick);
        }

        // ---------------- dispositivos ----------------

        private static IList DeviceList => (IList)IM_deviceList.GetValue(null);

        private static object KeyboardDev()
        {
            foreach (object d in DeviceList) if (TKeyboardDevice.IsInstanceOfType(d)) return d;
            return null;
        }

        private static object PadDev(int index)
        {
            foreach (object d in DeviceList)
                if (TXInput.IsInstanceOfType(d) && (int)(PlayerIndex)XI_playerIndex.GetValue(d) == index) return d;
            return null;
        }

        private static bool PadConnected(int index) => GamePad.GetState((PlayerIndex)index).IsConnected;
        private static int PadNumber(string cfg) => int.TryParse(cfg, out int n) && n >= 1 && n <= 4 ? n - 1 : -1;

        private static object ResolveP2Device()
        {
            string c = Config.P2Control;
            if (c == "ninguno") return null;
            if (c == "teclado") return KeyboardDev();
            int n = PadNumber(c);
            if (n >= 0) return PadDev(n);
            int p1Pad = PadNumber(Config.P1Control);
            var connected = new List<int>();
            for (int i = 0; i < 4; i++) if (i != p1Pad && PadConnected(i)) connected.Add(i);
            if (connected.Count == 0) return null;
            int pick = (Config.P1Control == "auto" && connected.Count >= 2) ? connected[1] : connected[0];
            return PadDev(pick);
        }

        private static object GetP2InputState()
        {
            object dev = ResolveP2Device();
            string label = DeviceLabel(dev);
            if (label != _lastP2Label) { _lastP2Label = label; Log.Write("P2 usa: " + label + "."); }
            return dev == null ? null : ID_InputState.GetValue(dev);
        }

        private static bool P1Allows(object dev, object p2dev)
        {
            string c = Config.P1Control;
            if (c == "teclado") return TKeyboardDevice.IsInstanceOfType(dev);
            int n = PadNumber(c);
            if (n >= 0 && PadConnected(n)) return dev == PadDev(n);
            return dev != p2dev;
        }

        private static string DeviceLabel(object dev)
        {
            if (dev == null) return "no device";
            if (TKeyboardDevice.IsInstanceOfType(dev)) return "keyboard";
            return "gamepad " + ((int)(PlayerIndex)XI_playerIndex.GetValue(dev) + 1);
        }

        private static string ControlLabel(string c, bool isP2)
        {
            switch (c)
            {
                case "auto":
                    if (!isP2) return "Auto";
                    object d = ResolveP2Device();
                    return d == null ? "Auto (no gamepad)" : "Auto (" + DeviceLabel(d) + ")";
                case "teclado": return "Keyboard";
                case "ninguno": return "None";
                default:
                    int n = PadNumber(c);
                    return "Gamepad " + (n + 1) + (PadConnected(n) ? "" : " (disconnected)");
            }
        }

        private static bool SceneActive(string name)
        {
            try
            {
                object sm = SS_SceneManager.GetValue(null);
                object scene = sm == null ? null : SM_GetScene.Invoke(sm, new object[] { name });
                return scene != null && !Scene_State.GetValue(scene).Equals(SceneInactive);
            }
            catch { return false; }
        }

        // Dueño del personaje que está eligiendo acción en combate (0 = nadie).
        private static int BattleInputOwner()
        {
            object m = _battleMember;
            if (m == null) return 0;
            object turn = BB_Turn.GetValue(m);
            if (turn == null || !Turn_State.GetValue(turn).Equals(TurnInputInProgress)) return 0;
            if (!SceneActive("SceneBattle")) return 0;
            return OwnerOf(m);
        }

        // Mensajes de combate que cierra cualquiera de los dos (robo, habilidad aprendida, huida,
        // victoria, recompensas, botín, derrota y diálogos).
        private static readonly string[] BattleMessageWindows =
        {
            "WindowStealResult", "WindowLearnMonsterMagic", "WindowEscape", "WindowVictory",
            "WindowReward", "WindowLoot", "WindowDefeat", "WindowDialog"
        };

        private static bool BattleMessageOpen()
        {
            object scene = SM_GetScene.Invoke(SS_SceneManager.GetValue(null), new object[] { "SceneBattle" });
            object windows = Scene_WindowManager.GetValue(scene);
            foreach (string name in BattleMessageWindows)
                if (Convert.ToInt32(WB_State.GetValue(WM_GetWindow.Invoke(windows, new object[] { name }))) >= Convert.ToInt32(WS_Input)) return true;
            return false;
        }

        private static object _battleCommandWindow;
        private static void BattleCommandSetup_Postfix(object __instance, object member)
        {
            _battleMember = member;
            _battleCommandWindow = __instance;
        }

        // Input del P1 (que el juego usa para todo): en el mapa, sin el control del P2;
        // en combate, cuando elige un personaje, solo con el control de su dueño; si nadie elige, con los dos.
        private static bool RefreshState_Prefix(object inputState, bool isEnabled)
        {
            try
            {
                if (inputState != IM_Player1.GetValue(null)) return true;
                UpdateToggle(isEnabled);
                if (!Config.CoopOn) return true; // apagado: todos los controles, como en el juego original
                if ((bool)IM_exclusive.GetValue(null)) return true;
                if (S == null && Config.P1Control == "auto") return true;

                object p2dev = S != null ? ResolveP2Device() : null;
                bool inBattle = S != null && SceneActive("SceneBattle");
                int owner = inBattle && p2dev != null && !BattleMessageOpen() ? BattleInputOwner() : 0;
                bool p2Turn = owner == 2;
                // Los dos manejan la interfaz si el P1 no puede caminar (diálogo, tienda, menú)
                // o si en combate nadie está eligiendo acción (mensajes, resultados).
                // El menú de uso rápido es solo del P1.
                bool shareUi = S != null && p2dev != null && (inBattle ? owner == 0 : !S.FieldFree && !_quickUseOpen);

                IS_Clear.Invoke(inputState, null);
                if (!isEnabled) return false;
                foreach (object dev in DeviceList)
                {
                    bool allowed = p2Turn ? dev == p2dev : (P1Allows(dev, p2dev) || (shareUi && dev == p2dev));
                    if (!allowed) continue;
                    if ((bool)IS_Apply.Invoke(inputState, new[] { ID_InputState.GetValue(dev) }))
                        IS_Device.SetValue(inputState, dev);
                }
                return false;
            }
            catch (Exception e)
            {
                LogOnce(e);
                return true;
            }
        }

        // ---------------- menú de pausa ----------------

        private static void FieldMenuCtor_Postfix(object __instance)
        {
            try
            {
                IList items = MenuItems(__instance);
                // Va antes de Guardar (índice 8 en el juego actual)
                int saveIndex = Math.Min(8, items.Count);
                object item = Activator.CreateInstance(TMenuItemHeader, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, new object[] { COOP_LABEL }, null);
                if (saveIndex > 0) MIB_OffsetY.SetValue(item, MIB_OffsetY.GetValue(items[saveIndex - 1]));
                items.Insert(saveIndex, item);
                _coopItems.Add(item);
                Log.Write("Opción Co-op agregada al menú de pausa (posición " + saveIndex + ").");
            }
            catch (Exception e) { Log.Write("No pude agregar Co-op al menú de pausa:\n" + e); }
        }

        private static int CoopIndex(object fieldMenu)
        {
            IList items = MenuItems(fieldMenu);
            for (int i = 0; i < items.Count; i++) if (_coopItems.Contains(items[i])) return i;
            return -1;
        }

        // El juego decide qué hacer según el número de la opción elegida. Para las opciones que
        // quedaron después de Co-op, le pasamos el número que tenían antes.
        private static bool FieldMenuUpdateInput_Prefix(object __instance, object inputState)
        {
            _savedIndexShift = -1;
            try
            {
                int coop = CoopIndex(__instance);
                if (coop < 0 || !In(inputState, IN_SELECT)) return true;
                int sel = SelectedIndex(__instance);
                if (sel == coop)
                {
                    OpenCoopScreen(__instance);
                    return false;
                }
                if (sel > coop)
                {
                    _savedIndexShift = sel;
                    SetSelectedIndex(__instance, sel - 1);
                }
            }
            catch (Exception e) { LogOnce(e); }
            return true;
        }

        private static void FieldMenuUpdateInput_Postfix(object __instance)
        {
            if (_savedIndexShift < 0) return;
            try
            {
                if (SelectedIndex(__instance) == _savedIndexShift - 1) SetSelectedIndex(__instance, _savedIndexShift);
            }
            catch (Exception e) { LogOnce(e); }
            _savedIndexShift = -1;
        }

        private static void OpenCoopScreen(object fieldMenu)
        {
            _fieldMenu = fieldMenu;
            _memberSelect = WFM_memberSelect.GetValue(fieldMenu);
            WFM_SetIsFaded.Invoke(fieldMenu, null);
            WB_SetLink2.Invoke(_memberSelect, new[] { fieldMenu, WFM_commandSelect.GetValue(fieldMenu) });
            WB_Setup.Invoke(_memberSelect, null);
            WB_State.SetValue(fieldMenu, WS_Visible);
            _coopScreen = true;
            _ctrlRow = Config.CoopOn ? -1 : 0;
            Sound(CueSelect);
            Log.Write("Pantalla Co-op abierta.");
        }

        private static bool Selectable(IList items, int i) => (bool)MIB_IsSelectable.GetValue(items[i]);

        // Pantalla de co-op. Tarjetas: Izq/Der/Seleccionar cambia el jugador del personaje.
        // Abajo de la última tarjeta están el interruptor de co-op y las filas de control (P1, P2): Izq/Der cambia el valor.
        // Con el co-op apagado solo se puede usar el interruptor.
        private static bool MemberSelectUpdateInput_Prefix(object __instance, object inputState)
        {
            if (!_coopScreen || __instance != _memberSelect) return true;
            try
            {
                if (In(inputState, IN_BACK)) { _coopScreen = false; _ctrlRow = -1; return true; }
                if (!Config.CoopOn)
                {
                    _ctrlRow = 0;
                    if (In(inputState, IN_LEFT) || In(inputState, IN_RIGHT) || In(inputState, IN_SELECT)) SetCoop(true);
                    return false;
                }
                IList items = MenuItems(__instance);
                int first = -1, last = -1;
                for (int i = 0; i < items.Count; i++) if (Selectable(items, i)) { if (first < 0) first = i; last = i; }

                if (_ctrlRow >= 0)
                {
                    if (In(inputState, IN_UP))
                    {
                        if (_ctrlRow > 0) _ctrlRow--;
                        else { _ctrlRow = -1; if (last >= 0) SetSelectedIndex(__instance, last); }
                        Sound(CueMove);
                    }
                    else if (In(inputState, IN_DOWN))
                    {
                        if (_ctrlRow < 2) _ctrlRow++;
                        else { _ctrlRow = -1; if (first >= 0) SetSelectedIndex(__instance, first); }
                        Sound(CueMove);
                    }
                    else if (In(inputState, IN_LEFT) || In(inputState, IN_RIGHT) || In(inputState, IN_SELECT))
                    {
                        if (_ctrlRow == 0) { SetCoop(false); return false; }
                        int dir = In(inputState, IN_LEFT) ? -1 : 1;
                        if (_ctrlRow == 1) Config.P1Control = Cycle(P1ControlOptions, Config.P1Control, dir);
                        else Config.P2Control = Cycle(P2ControlOptions, Config.P2Control, dir);
                        Config.Save();
                        Sound(CueMove);
                    }
                    return false;
                }

                int sel = SelectedIndex(__instance);
                if (In(inputState, IN_DOWN) && (sel == last || last < 0)) { _ctrlRow = 0; Sound(CueMove); return false; }
                if (In(inputState, IN_UP) && (sel == first || first < 0)) { _ctrlRow = 2; Sound(CueMove); return false; }
                if (In(inputState, IN_PAGE_LEFT) || In(inputState, IN_PAGE_RIGHT)) return false;

                Array members = PartyMembers();
                object member = members != null && sel >= 0 && sel < members.Length ? members.GetValue(sel) : null;
                if (In(inputState, IN_LEFT) || In(inputState, IN_RIGHT) || In(inputState, IN_SELECT))
                {
                    if (Present(member)) { SetOwner(member, OwnerOf(member) == 1 ? 2 : 1); Sound(CueMove); }
                    return false;
                }
            }
            catch (Exception e) { LogOnce(e); }
            return true;
        }

        // Con el cursor en los controles, las tarjetas se actualizan como "visibles" (sin cursor).
        private static bool _stateSwapped;
        private static void WindowUpdate_Prefix(object __instance)
        {
            _stateSwapped = false;
            if (!_coopScreen || _ctrlRow < 0 || __instance != _memberSelect) return;
            if (!WB_State.GetValue(__instance).Equals(WS_Input)) return;
            WB_State.SetValue(__instance, WS_Visible);
            _stateSwapped = true;
        }

        private static void WindowUpdate_Postfix(object __instance)
        {
            if (!_stateSwapped || __instance != _memberSelect) return;
            _stateSwapped = false;
            if (WB_State.GetValue(__instance).Equals(WS_Visible)) WB_State.SetValue(__instance, WS_Input);
        }

        private static void MemberSelectClose_Postfix(object __instance)
        {
            if (__instance == _memberSelect) { _coopScreen = false; _ctrlRow = -1; }
        }

        private static void RefreshP1Appearance()
        {
            try { if (_field != null) M(TPlayer, "RefreshVisibleMember").Invoke(VF_player.GetValue(_field), null); } catch { }
        }

        private static string Cycle(string[] options, string current, int dir)
        {
            int i = Math.Max(Array.IndexOf(options, current), 0);
            return options[(i + dir + options.Length) % options.Length];
        }

        // ---------------- dibujo ----------------

        private static readonly Color TXT = new Color(255, 255, 231);           // CWindow.COLOR_BASE
        private static readonly Color P1_COLOR = new Color(32, 190, 250);        // CWindow.COLOR_MP
        private static readonly Color P2_COLOR = new Color(255, 166, 0);         // CWindow.COLOR_AP
        private static Color PlayerColor(int p) => p == 2 ? P2_COLOR : P1_COLOR;

        private static void Text(object font, string text, float x, float y, Color color)
        {
            Fonts_Draw.Invoke(null, new object[] { font, text, new Vector2(x, y), color });
        }

        private static void WinSkin(int index, float x, float y, int w, int h, float a) =>
            WinSkin_Draw.Invoke(((Array)CW_WinSkins.GetValue(null)).GetValue(index), new object[] { new Vector2(x, y), w, h, a });

        private static void MenuButton(float x, float y, int w, float a) =>
            MenuSkin_Draw.Invoke(((Array)CW_MenuSkins.GetValue(null)).GetValue(0), new object[] { new Vector2(x, y), w, LabelNone, 0, a });

        private static void Cursor(SpriteBatch b, float x, float rowY, float a)
        {
            if (_cursorTex == null) _cursorTex = (Texture2D)Cache_Texture.Invoke(null, new object[] { "Window/Cursor" });
            float anim = 0f;
            try { anim = ((float[])CW_AnimOffset.GetValue(null))[(int)Menu_animFrame.GetValue(WB_Menu.GetValue(_memberSelect))]; } catch { }
            b.Draw(_cursorTex, new Vector2((int)(x - _cursorTex.Width + anim), (int)(rowY + 21 - 27)), Color.White * a);
        }

        // En lugar de Oro/Región/Hogar, con el mismo estilo: Co-op / P1 / P2 (solo Co-op si está apagado).
        private static bool PartySummaryDraw_Prefix(object __instance)
        {
            if (!_coopScreen) return true;
            bool begun = false;
            var batch = (SpriteBatch)G_SpriteBatch.GetValue(null);
            try
            {
                float a = (float)WB_visibility.GetValue(__instance);
                int x = (int)WB_x.GetValue(__instance), y = (int)WB_y.GetValue(__instance), w = (int)WB_width.GetValue(__instance);
                G_SpriteBatchBegin.Invoke(null, null);
                begun = true;
                const int margin = 180;
                bool on = Config.CoopOn;
                for (int i = 0; i < (on ? 3 : 1); i++) WinSkin(10, x, y + 42 * i, w, 42, a);
                Text(FontSmall, "Co-op", x, y, TXT * a);
                Text(FontStandard, (on ? "On" : "Off") + " (" + TOGGLE_HINT + ")", x + margin, y, TXT * a);
                if (_ctrlRow >= 0) Cursor(batch, x, y + 42 * _ctrlRow, a);
                if (!on) return false;
                Text(FontSmall, "P1", x, y + 42, P1_COLOR * a);
                Text(FontStandard, ControlLabel(Config.P1Control, false), x + margin, y + 42, TXT * a);
                Text(FontSmall, "P2", x, y + 84, P2_COLOR * a);
                Text(FontStandard, ControlLabel(Config.P2Control, true), x + margin, y + 84, TXT * a);
            }
            catch (Exception e) { LogOnce(e); }
            finally { if (begun) { try { batch.End(); } catch { } } }
            return false;
        }

        private static void SceneManagerDraw_Postfix()
        {
            if (!(bool)LH_ContentLoaded.GetValue(null)) return;
            var batch = (SpriteBatch)G_SpriteBatch.GetValue(null);
            var px = (Texture2D)G_Pixel.GetValue(null);
            if (batch == null || px == null) return;
            bool begun = false;
            try
            {
                int h = (int)G_ResHeight.GetValue(null);
                G_SpriteBatchBegin.Invoke(null, null);
                begun = true;

                if (_coopScreen && _fieldMenu != null && _memberSelect != null) DrawCoopScreen(batch, px, h);

                int owner = BattleInputOwner();
                if (S != null && owner > 0 && _battleCommandWindow != null) DrawTurnLabel(owner);
                DrawToggleNotice();
            }
            catch (Exception e)
            {
                if (_drawErrors++ == 0)
                    Log.Write("Aviso al dibujar (se reintenta):\n" + (e is TargetInvocationException t && t.InnerException != null ? t.InnerException : e));
            }
            finally
            {
                if (begun) { try { batch.End(); } catch { } }
            }
        }

        // "P1's turn" / "P2's turn" justo arriba del menú de acciones, con el estilo de línea del juego.
        private static void DrawTurnLabel(int owner)
        {
            float a = (float)WB_visibility.GetValue(_battleCommandWindow);
            if (a <= 0f) return;
            int x = (int)WB_x.GetValue(_battleCommandWindow), y = (int)WB_y.GetValue(_battleCommandWindow);
            int w = (int)WB_width.GetValue(_battleCommandWindow);
            int ly = y - 42 - 34;
            WinSkin(10, x, ly, w, 42, a);
            Text(FontStandard, "P" + owner + "'s turn", x, ly, PlayerColor(owner) * a);
        }

        private static void DrawCoopScreen(SpriteBatch b, Texture2D px, int screenH)
        {
            float a = (float)WB_visibility.GetValue(_memberSelect);
            if (a <= 0f) return;

            if (!Config.CoopOn) return; // sin co-op no hay reparto

            // Botón P1/P2 al lado de cada tarjeta, con el mismo estilo de botón del menú del juego
            int mx = (int)WB_x.GetValue(_memberSelect), my = (int)WB_y.GetValue(_memberSelect), mw = (int)WB_width.GetValue(_memberSelect);
            object skin = Menu_Skin.GetValue(WB_Menu.GetValue(_memberSelect));
            int lineH = (int)Skin_LineHeight.GetValue(skin), pitch = lineH + (int)Skin_LineSpacing.GetValue(skin);
            Array members = PartyMembers();
            for (int i = 0; members != null && i < members.Length && i < 4; i++)
            {
                object m = members.GetValue(i);
                if (!Present(m)) continue;
                int owner = OwnerOf(m);
                int tx = mx + mw + 24, ty = my + i * pitch + lineH / 2 - 21;
                MenuButton(tx, ty, 96, a);
                Text(FontStandard, "P" + owner, tx + 30, ty, PlayerColor(owner) * a);
            }
        }
    }
}
