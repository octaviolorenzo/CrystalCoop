using System;
using System.Collections;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework.Input;

namespace CrystalCoop
{
    // - Teclas rápidas del P1 para el quintar de la flauta (Quintar Flute) y el íbice de la campana (Ibek Bell):
    //   hacen lo mismo que elegir el instrumento en el menú de uso rápido (F), sin abrirlo.
    //   La misma tecla lo baja. Funcionan también con el co-op apagado.
    // - El menú de uso rápido lo maneja solo el P1.
    internal static partial class Coop
    {
        // Marca en el tercer parámetro de SetMount (el juego no lo usa): la montura la pidió el P1 con la tecla rápida.
        private const int P1_SHORTCUT = 0x51;
        private const int MOUNT_SOUND_AND_DISMOUNT_EVENTS = 12; // lo mismo que pasa el juego al usar el instrumento

        private static FieldInfo SS_ControlsData, CD_KeyboardMapping, MS_IsActive;
        private static MethodInfo EAP_QueueAnonymous;
        private static object AnonOpenQuickUse;
        private static int _fluteMount, _bellMount;
        private static bool _quickUseOpen;    // el P1 abrió el menú de uso rápido y todavía no lo cerró
        private static Keys _conflictLogged;

        private static void InstallShortcut(Assembly game, Harmony h)
        {
            Type tControls = game.GetType("Sang.PartyData.ControlsData", true);
            Type tAnon = AnonSetMount.GetType();
            SS_ControlsData = F(TSangServices, "ControlsData");
            CD_KeyboardMapping = F(tControls, "KeyboardMapping");
            MS_IsActive = F(SS_MenuState.FieldType, "IsActive");
            EAP_QueueAnonymous = M(TEap, "QueueAnonymousAction", tAnon, typeof(int), typeof(int), typeof(int), typeof(int));
            AnonOpenQuickUse = Enum.Parse(tAnon, "OpenQuickUse");
            _fluteMount = Convert.ToInt32(Enum.Parse(TMountType, "QuintarDefault"));
            _bellMount = Convert.ToInt32(Enum.Parse(TMountType, "IbekDefault"));
            h.Patch(M(TEntityAction, "ProcessWait"), prefix: HM(nameof(ProcessWait_Prefix)));
        }

        // ---------------- menú de uso rápido ----------------

        // El juego baja MenuState.IsActive al salir del menú. Lo que se abra después desde ahí
        // (una tienda, el diálogo de un NPC) vuelve a ser de los dos.
        private static void ProcessWait_Prefix()
        {
            if (!_quickUseOpen) return;
            Guard(() => { if (!(bool)MS_IsActive.GetValue(SS_MenuState.GetValue(null))) _quickUseOpen = false; });
        }

        // ---------------- teclas rápidas de monturas ----------------

        // Se llama una vez por frame, después de que el juego procesó los controles del mapa.
        private static void UpdateMountKeys(object field, object inputState)
        {
            UpdateMountKey(field, inputState, Config.QuintarKey, _fluteMount);
            UpdateMountKey(field, inputState, Config.IbekKey, _bellMount);
        }

        private static void UpdateMountKey(object field, object inputState, Keys key, int mount)
        {
            if (key == Keys.None || field != _field || inputState == IM_BLANK.GetValue(null)) return;
            object kb = KeyboardDev();
            if (kb == null || !((KeyboardState)KB_currentState.GetValue(kb)).IsKeyDown(key)
                || !((KeyboardState)KB_previousState.GetValue(kb)).IsKeyUp(key)) return;
            if (S != null && !P1Allows(kb, ResolveP2Device())) return; // el teclado es del P2
            if (KeyInUse(key)) return;
            object eap = VF_eap.GetValue(field);
            if ((bool)EAP_IsBusy.GetValue(eap)) return;

            int target;
            if (MountOf(VF_player.GetValue(field)) == mount && !(bool)P_sIsRiding.GetValue(null)) target = 0;
            else if (HasInstrument(mount)) target = mount;
            else { Sound(CueDisabled); return; }
            EAP_QueueAnonymous.Invoke(eap, new[] { AnonSetMount, target, MOUNT_SOUND_AND_DISMOUNT_EVENTS, P1_SHORTCUT, 0 });
        }

        // Si el jugador asignó esa tecla en los controles del juego, gana el juego.
        private static bool KeyInUse(Keys key)
        {
            bool used = key == TOGGLE_KEY;
            foreach (Keys k in (Keys[,])CD_KeyboardMapping.GetValue(SS_ControlsData.GetValue(null))) used |= k == key;
            if (used && _conflictLogged != key)
            {
                _conflictLogged = key;
                Log.Write("La tecla rápida " + key + " ya se usa para otra cosa. Cambiá QuintarKey o IbekKey en CrystalCoop.ini.");
            }
            return used;
        }

        private static bool HasInstrument(int mount)
        {
            object data = SS_DataManager.GetValue(null);
            object owned = Party_Items.GetValue(SS_Party.GetValue(null));
            var abilities = (Array)DM_Abilities.GetValue(data);
            foreach (object item in (IEnumerable)DM_Items.GetValue(data))
            {
                if (item == null || !(Item_AbilityID.GetValue(item) is int id)) continue;
                object ability = abilities.GetValue(id);
                if (ability == null || !(bool)HA_ContainsTag.Invoke(null, new[] { ability, TagSetMount })) continue;
                if ((int)HA_GetTagValue1.Invoke(null, new[] { ability, TagSetMount }) != mount) continue;
                if ((int)Items_Quantity.Invoke(owned, new[] { item }) > 0 && (bool)HI_CanUse.Invoke(null, new[] { item, ability })) return true;
            }
            return false;
        }
    }
}
