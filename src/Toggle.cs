using System;
using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

namespace CrystalCoop
{
    // Prender y apagar el co-op durante la partida: F9 en el teclado, los dos sticks apretados (L3+R3)
    // en cualquier mando, o la fila "Co-op" de la pantalla Co-op.
    // Apagado, S es null: no hay P2 en el mapa y todos los controles manejan el juego, como sin el mod.
    internal static partial class Coop
    {
        private const Keys TOGGLE_KEY = Keys.F9; // el juego no usa las teclas F ni deja asignarlas
        private const string TOGGLE_HINT = "F9 / L3+R3";
        private const int NOTICE_MS = 2000;

        private static FieldInfo XI_previousState, KB_previousState;
        private static object _field;          // VoxelField de la partida (null en el título)
        private static int _keptNpcMount;      // montura de NPC que tenía el P2 al apagar el co-op
        private static bool _noticeOn;
        private static int _noticeTick;

        private static void InstallToggle()
        {
            XI_previousState = F(TXInput, "_previousState");
            KB_previousState = F(TKeyboardDevice, "_previousState");
        }

        private static bool SticksDown(GamePadState p) => p.IsButtonDown(Buttons.LeftStick) && p.IsButtonDown(Buttons.RightStick);

        private static bool TogglePressed()
        {
            foreach (object dev in DeviceList)
            {
                if (TKeyboardDevice.IsInstanceOfType(dev))
                {
                    if (((KeyboardState)KB_currentState.GetValue(dev)).IsKeyDown(TOGGLE_KEY)
                        && ((KeyboardState)KB_previousState.GetValue(dev)).IsKeyUp(TOGGLE_KEY)) return true;
                }
                else if (TXInput.IsInstanceOfType(dev)
                    && SticksDown((GamePadState)XI_currentState.GetValue(dev))
                    && !SticksDown((GamePadState)XI_previousState.GetValue(dev))) return true;
            }
            return false;
        }

        // Una vez por frame, con los controles recién leídos y antes de repartirlos.
        private static void UpdateToggle(bool windowActive)
        {
            if (_field == null) return;
            if (windowActive && TogglePressed()) SetCoop(!Config.CoopOn);
            // En combate el mapa no se actualiza: si el co-op se prendió ahí, el P2 se crea acá.
            if (Config.CoopOn && S == null && !SceneActive("SceneTransition")) EnsureP2(_field);
        }

        private static void SetCoop(bool on)
        {
            if (Config.CoopOn == on) return;
            Config.CoopOn = on;
            Config.Save();
            if (!on)
            {
                _keptNpcMount = S != null && S.OnNpcMount ? S.NpcMount : 0;
                S = null;
                if (_coopScreen) _ctrlRow = 0; // la única fila que queda
            }
            RefreshP1Appearance();
            Sound(on ? CueSelect : CueBack);
            _noticeOn = true;
            _noticeTick = Environment.TickCount;
            Log.Write("Co-op " + (on ? "activado." : "desactivado."));
        }

        // Crea al P2 si todavía no existe para este mapa. False si el P1 todavía no está listo.
        private static bool EnsureP2(object field)
        {
            object world = VF_world.GetValue(field);
            object p1 = VF_player.GetValue(field);
            if (world == null || p1 == null) return false;
            object p1e = P_Entity.GetValue(p1);
            if (!(bool)E_IsInWorldBuffer.GetValue(p1e)) return false;
            if (S != null && S.Field == field && S.World == world) return true;

            Create(field, world, p1e);
            // Si el P1 sigue en una montura de NPC, el P2 vuelve con la misma.
            int mount = MountOf(p1);
            string name = Enum.GetName(TMountType, mount);
            if (FamilyOf(mount) != null && (mount == _keptNpcMount || name.EndsWith("Rental")))
            {
                S.NpcMount = mount;
                S.OnNpcMount = true;
                SetP2Mount(S, mount, false);
            }
            _keptNpcMount = 0;
            return true;
        }

        // Aviso corto arriba en el centro. En la pantalla Co-op no hace falta: se ve en su fila.
        private static void DrawToggleNotice()
        {
            if (!_noticeOn) return;
            int age = unchecked(Environment.TickCount - _noticeTick);
            if (age < 0 || age > NOTICE_MS) { _noticeOn = false; return; }
            if (_coopScreen) return;
            float a = Math.Min(1f, (NOTICE_MS - age) / 400f);
            const int w = 260;
            int x = ((int)G_ResWidth.GetValue(null) - w) / 2;
            WinSkin(10, x, 60, w, 42, a);
            Text(FontStandard, Config.CoopOn ? "Co-op on" : "Co-op off", x, 60, (Config.CoopOn ? P2_COLOR : TXT) * a);
        }
    }
}
