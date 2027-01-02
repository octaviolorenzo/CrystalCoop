using System;
using System.Collections;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework.Input;

namespace CrystalCoop
{
    // - Teclas rápidas del P1 para el quintar de la flauta (Quintar Flute), el íbice de la campana (Ibek Bell)
    //   y el búho del tambor (Owl Drum):
    //   hacen lo mismo que elegir el instrumento en el menú de uso rápido (F), sin abrirlo.
    //   La misma tecla lo baja. Funcionan también con el co-op apagado.
    // - Otra para el quintar dorado criado por el grupo. Pide la Quintar Ocarina, como el juego, pero no cambia
    //   cuál es el quintar elegido para la ocarina.
    // - El menú de uso rápido lo maneja solo el P1.
    internal static partial class Coop
    {
        // Marca en el tercer parámetro de SetMount (el juego no lo usa): la montura la pidió el P1 con la tecla rápida.
        private const int P1_SHORTCUT = 0x51;
        private const int P1_SHORTCUT_OCARINA = 0x52; // igual, y además es el quintar elegido para la ocarina
        private const int MOUNT_SOUND_AND_DISMOUNT_EVENTS = 12; // lo mismo que pasa el juego al usar el instrumento

        private static FieldInfo SS_ControlsData, CD_KeyboardMapping, MS_IsActive, MS_SetMountIsMyQuintar;
        private static MethodInfo EAP_QueueAnonymous;
        private static object AnonOpenQuickUse;
        private static int _fluteMount, _bellMount, _drumMount, _goldMount;
        private static bool _quickUseOpen;    // el P1 abrió el menú de uso rápido y todavía no lo cerró
        private static Keys _conflictLogged;

        private static void InstallShortcut(Assembly game, Harmony h)
        {
            Type tControls = game.GetType("Sang.PartyData.ControlsData", true);
            Type tAnon = AnonSetMount.GetType();
            SS_ControlsData = F(TSangServices, "ControlsData");
            CD_KeyboardMapping = F(tControls, "KeyboardMapping");
            MS_SetMountIsMyQuintar = F(SS_MenuState.FieldType, "SetMountIsMyQuintar");
            MS_IsActive = F(SS_MenuState.FieldType, "IsActive");
            EAP_QueueAnonymous = M(TEap, "QueueAnonymousAction", tAnon, typeof(int), typeof(int), typeof(int), typeof(int));
            AnonOpenQuickUse = Enum.Parse(tAnon, "OpenQuickUse");
            _fluteMount = Convert.ToInt32(Enum.Parse(TMountType, "QuintarDefault"));
            _bellMount = Convert.ToInt32(Enum.Parse(TMountType, "IbekDefault"));
            _drumMount = Convert.ToInt32(Enum.Parse(TMountType, "OwlDefault"));
            _goldMount = Convert.ToInt32(Enum.Parse(TMountType, "QuintarGold"));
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
            UpdateMountKey(field, inputState, Config.OwlKey, _drumMount);
            UpdateMountKey(field, inputState, Config.GoldQuintarKey, _goldMount);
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

            int target, mark = P1_SHORTCUT;
            bool gold = mount == _goldMount;
            if (MountOf(VF_player.GetValue(field)) == mount && (gold || !(bool)P_sIsRiding.GetValue(null))) target = 0;
            else if (gold)
            {
                if (!HasGoldQuintar(out bool active)) { Sound(CueDisabled); return; }
                target = mount;
                if (active) mark = P1_SHORTCUT_OCARINA;
            }
            else if (HasInstrument(mount)) target = mount;
            else { Sound(CueDisabled); return; }
            EAP_QueueAnonymous.Invoke(eap, new[] { AnonSetMount, target, MOUNT_SOUND_AND_DISMOUNT_EVENTS, mark, 0 });
        }

        // Si el jugador asignó esa tecla en los controles del juego, gana el juego.
        private static bool KeyInUse(Keys key)
        {
            bool used = key == TOGGLE_KEY;
            foreach (Keys k in (Keys[,])CD_KeyboardMapping.GetValue(SS_ControlsData.GetValue(null))) used |= k == key;
            if (used && _conflictLogged != key)
            {
                _conflictLogged = key;
                Log.Write("La tecla rápida " + key + " ya se usa para otra cosa. Se cambia en CrystalCoop.ini.");
            }
            return used;
        }

        // Un quintar dorado ya nacido en el criadero del grupo, y la ocarina para llamarlo.
        // active: es el que está elegido para la ocarina.
        private static bool HasGoldQuintar(out bool active)
        {
            object quest = Party_QuestState.GetValue(SS_Party.GetValue(null));
            var quintars = (Array)Q_Quintars.GetValue(quest);
            var types = (Array)CQ_mountTypes.GetValue(null);
            int slot = (int)Q_ActiveSlot.GetValue(quest);
            bool found = active = false;
            for (int i = 0; i < quintars.Length; i++)
            {
                object q = quintars.GetValue(i);
                if (!(bool)MQ_IsPresent.GetValue(q) || (bool)MQ_IsNew.GetValue(q)) continue;
                if (Convert.ToInt32(types.GetValue(Convert.ToInt32(MQ_Type.GetValue(q)))) != _goldMount) continue;
                found = true;
                active |= i == slot;
            }
            return found && HasInstrument(OCARINA);
        }

        private const int OCARINA = -1;

        // mount: la montura del instrumento, u OCARINA para la que llama al quintar propio.
        private static bool HasInstrument(int mount)
        {
            object data = SS_DataManager.GetValue(null);
            object owned = Party_Items.GetValue(SS_Party.GetValue(null));
            var abilities = (Array)DM_Abilities.GetValue(data);
            foreach (object item in (IEnumerable)DM_Items.GetValue(data))
            {
                if (item == null || !(Item_AbilityID.GetValue(item) is int id)) continue;
                object ability = abilities.GetValue(id);
                if (ability == null || !(bool)HA_ContainsTag.Invoke(null, new[] { ability, mount == OCARINA ? TagMyQuintar : TagSetMount })) continue;
                if (mount != OCARINA && (int)HA_GetTagValue1.Invoke(null, new[] { ability, TagSetMount }) != mount) continue;
                if ((int)Items_Quantity.Invoke(owned, new[] { item }) > 0 && (bool)HI_CanUse.Invoke(null, new[] { item, ability })) return true;
            }
            return false;
        }
    }
}
