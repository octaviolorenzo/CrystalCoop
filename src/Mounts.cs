using System;
using System.Collections;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

namespace CrystalCoop
{
    // Monturas del P2.
    // - Las que da un NPC (quintar o salmón rentado, establo): cuando el P1 monta, el P2 monta lo mismo,
    //   y las pierde cuando el P1 deja esa montura.
    // - Las de instrumentos: el P2 tiene un botón fijo por animal, que solo lo afecta a él.
    //   Usa los instrumentos del inventario del grupo, así que hay que tenerlos.
    internal static partial class Coop
    {
        private const int IN_QUICK_USE = 7, IN_MAP = 16;
        private const int LAST_RIDEABLE = 14; // MountType: 1..14 son monturas del jugador; desde 15, NPCs y escenas

        private static readonly string[] MountFamilies = { "Quintar", "Ibek", "Owl", "Salmon" };

        private static Type TMountType;
        private static FieldInfo CF_mountedMesh, W_particleEngine, EA_player, SS_MenuState, MS_SetMountTypeFlag, SS_DataManager;
        private static FieldInfo DM_Items, DM_Abilities, Item_AbilityID, Party_Items, Party_QuestState, Q_Quintars, Q_ActiveSlot;
        private static FieldInfo MQ_IsPresent, MQ_IsNew, MQ_Type, CQ_mountTypes, E_SwimType, E_LavaType, E_GlideForce, XI_currentState, KB_currentState;
        private static MethodInfo P_GetMountType, P_SetMountType, P_PreRender, W_GetLighting, PartE_Add;
        private static MethodInfo HA_ContainsTag, HA_GetTagValue1, HI_CanUse, Items_Quantity;
        private static ConstructorInfo Mesh_ctor;
        private static object ParticleMountPoof, CueMount, CueDismount, CueDisabled, TagSetMount, TagMyQuintar, AnonSetMount, SwimDies;

        private static void InstallMounts(Assembly game, Harmony h)
        {
            Type T(string n) => game.GetType(n, true);
            TMountType = T("Sang.Field.Enums.MountType");
            Type tCField = T("Sang.Field.CField");
            Type tMesh = T("Sang.Field.Mesh.MeshMountedActor");
            Type tParticleEngine = T("Sang.Voxel.ParticleEngine");
            Type tParticleType = T("Sang.Voxel.Particle.ParticleType");
            Type tAnon = T("Sang.Field.Enums.EntityActionAnonymousType");
            Type tMenuState = T("Sang.Field.MenuState");
            Type tDataManager = T("Sang.SangData.SangDataManager");
            Type tItem = T("Sang.SangData.SangItem");
            Type tAbility = T("Sang.SangData.SangAbility");
            Type tTag = T("Sang.SangData.SangDataEnums.SangAbilityModTag");
            Type tHAbility = T("Sang.SangData.HAbility");
            Type tParty = T("Sang.PartyData.Party");
            Type tQuest = T("Sang.PartyData.QuestStateData");
            Type tMyQuintar = T("Sang.PartyData.MyQuintarData");
            Type tCue = T("Sang.Audio.EffectCue");

            P_GetMountType = M(TPlayer, "GetMountType");
            P_SetMountType = M(TPlayer, "SetMountType", TMountType, typeof(bool?), typeof(bool));
            P_PreRender = M(TPlayer, "PreRender");
            CF_mountedMesh = F(tCField, "ACTOR_MOUNTED_MESH");
            Mesh_ctor = AccessTools.Constructor(tMesh, Type.EmptyTypes) ?? throw Missing("MeshMountedActor()");
            W_particleEngine = F(TVoxelWorld, "ParticleEngine");
            W_GetLighting = M(TVoxelWorld, "GetPositionLightingRGBW", typeof(Vector3).MakeByRefType(), typeof(Vector4).MakeByRefType());
            PartE_Add = M(tParticleEngine, "Add", tParticleType, typeof(Vector3), typeof(Vector4));
            ParticleMountPoof = Enum.Parse(tParticleType, "MountPoof");
            E_SwimType = F(TPhysicsEntity, "SwimType");
            E_LavaType = F(TPhysicsEntity, "LavaType");
            E_GlideForce = F(TPhysicsEntity, "GlideForce");
            SwimDies = Enum.Parse(E_SwimType.FieldType, "Dies");

            XI_currentState = F(TXInput, "_currentState");
            KB_currentState = F(TKeyboardDevice, "_currentState");

            EA_player = F(TEntityAction, "_player");
            SS_MenuState = F(TSangServices, "MenuState");
            MS_SetMountTypeFlag = F(tMenuState, "SetMountTypeFlag");
            AnonSetMount = Enum.Parse(tAnon, "SetMount");

            SS_DataManager = F(TSangServices, "SangDataManager");
            DM_Items = F(tDataManager, "Items");
            DM_Abilities = F(tDataManager, "Abilities");
            Item_AbilityID = F(tItem, "AbilityID");
            Party_Items = F(tParty, "Items");
            Items_Quantity = M(Party_Items.FieldType, "Quantity", tItem);
            HA_ContainsTag = M(tHAbility, "ContainsTag", tAbility, tTag);
            HA_GetTagValue1 = M(tHAbility, "GetTagValue1", tAbility, tTag);
            HI_CanUse = M(T("Sang.SangData.HItem"), "CanUseItemAbility", tItem, tAbility);
            TagSetMount = Enum.Parse(tTag, "SetMountType");
            TagMyQuintar = Enum.Parse(tTag, "SetMountToMyQuintar");
            Party_QuestState = F(tParty, "QuestState");
            Q_Quintars = F(tQuest, "Quintars");
            Q_ActiveSlot = F(tQuest, "ActiveQuintarSlot");
            MQ_IsPresent = F(tMyQuintar, "IsPresent");
            MQ_IsNew = F(tMyQuintar, "IsNew");
            MQ_Type = F(tMyQuintar, "Type");
            CQ_mountTypes = F(T("Sang.PartyData.CQuest"), "MY_QUINTAR_MOUNT_TYPES");

            CueMount = Enum.Parse(tCue, "FieldMount");
            CueDismount = Enum.Parse(tCue, "FieldDismount");
            CueDisabled = Enum.Parse(tCue, "UICursorDisabled");

            h.Patch(M(TEntityAction, "InterpretAnonymousAction", tAnon, typeof(int), typeof(int), typeof(int), typeof(int)),
                prefix: HM(nameof(AnonymousAction_Prefix)), postfix: HM(nameof(AnonymousAction_Postfix)));
            Post(h, P_PreRender, nameof(PreRender_Postfix));
        }

        private static int MountOf(object player) => Convert.ToInt32(P_GetMountType.Invoke(player, null));

        // "Quintar", "Ibek", "Owl" o "Salmon"; null si no es una montura del jugador.
        private static string FamilyOf(int mount)
        {
            if (mount < 1 || mount > LAST_RIDEABLE) return null;
            string name = Enum.GetName(TMountType, mount);
            foreach (string f in MountFamilies) if (name != null && name.StartsWith(f)) return f;
            return null;
        }

        private static void SetP2Mount(State s, int mount, bool sound)
        {
            if (MountOf(s.Player2) == mount) return;
            // SetMountType también escribe los campos estáticos que el juego usa para saber
            // qué monta el P1 (condiciones de NPCs, menús): se restauran siempre.
            object type = P_sMountType.GetValue(null);
            object riding = P_sIsRiding.GetValue(null);
            try { P_SetMountType.Invoke(s.Player2, new object[] { Enum.ToObject(TMountType, mount), null, false }); }
            finally
            {
                P_sMountType.SetValue(null, type);
                P_sIsRiding.SetValue(null, riding);
            }

            object pos = E_Pos.GetValue(s.Entity2);
            object[] light = { pos, default(Vector4) };
            W_GetLighting.Invoke(s.World, light);
            PartE_Add.Invoke(W_particleEngine.GetValue(s.World), new[] { ParticleMountPoof, pos, light[1] });
            if (sound) Sound(mount != 0 ? CueMount : CueDismount);
            Log.Write("P2 " + (mount != 0 ? "monta: " + Enum.GetName(TMountType, mount) : "se baja de la montura") + ".");
        }

        // ---------------- monturas de NPCs ----------------

        private static void AnonymousAction_Prefix(object __instance, object anonymousType, int anonymousParam3, out int __state)
        {
            __state = -1;
            if (AnonOpenQuickUse.Equals(anonymousType)) _quickUseOpen = true;
            if (anonymousParam3 == P1_SHORTCUT_OCARINA && AnonSetMount.Equals(anonymousType))
                Guard(() => MS_SetMountIsMyQuintar.SetValue(SS_MenuState.GetValue(null), true));
            State s = S;
            if (s == null || !AnonSetMount.Equals(anonymousType)) return;
            try
            {
                object p1 = EA_player.GetValue(__instance);
                if (p1 != VF_player.GetValue(s.Field)) return;
                // Los instrumentos, la tecla rápida y "Desmontar" del menú son solo del P1.
                if (anonymousParam3 == P1_SHORTCUT || anonymousParam3 == P1_SHORTCUT_OCARINA) return;
                if ((bool)MS_SetMountTypeFlag.GetValue(SS_MenuState.GetValue(null))) return;
                __state = MountOf(p1);
            }
            catch (Exception e) { LogOnce(e); }
        }

        private static void AnonymousAction_Postfix(int anonymousParam1, int __state)
        {
            State s = S;
            if (s == null || __state < 0) return;
            Guard(() =>
            {
                if (FamilyOf(anonymousParam1) != null)
                {
                    s.NpcMount = anonymousParam1;
                    s.OnNpcMount = true;
                    SetP2Mount(s, anonymousParam1, false);
                }
                else if (anonymousParam1 == 0 && __state <= LAST_RIDEABLE)
                {
                    // Un NPC o un viaje hace desmontar: vale para los dos.
                    s.NpcMount = 0;
                    s.OnNpcMount = false;
                    SetP2Mount(s, 0, false);
                }
            });
        }

        // La montura de NPC termina cuando el P1 deja de usarla (se bajó, cambió de montura o murió).
        private static void CheckNpcMount(State s, object p1)
        {
            if (s.NpcMount == 0) return;
            int m1 = MountOf(p1);
            if (m1 == s.NpcMount || m1 > LAST_RIDEABLE) return;
            s.NpcMount = 0;
            if (!s.OnNpcMount) return;
            s.OnNpcMount = false;
            SetP2Mount(s, 0, true);
        }

        // ---------------- botones de montura del P2 ----------------

        // X / LB / RB / Back en el mando; uso rápido, página izq., página der. y mapa en el teclado.
        private static void UpdateMountButtons(State s, object p2State, bool busy)
        {
            var now = new bool[MountFamilies.Length];
            if (p2State != null)
            {
                var input = (bool[])IS_Input.GetValue(p2State);
                now[0] = input[IN_QUICK_USE];
                now[1] = input[IN_PAGE_LEFT];
                now[2] = input[IN_PAGE_RIGHT];
                now[3] = input[IN_MAP];
                object dev = ResolveP2Device();
                if (TXInput.IsInstanceOfType(dev))
                    now[3] |= ((GamePadState)XI_currentState.GetValue(dev)).IsButtonDown(Buttons.Back);
            }
            bool[] prev = s.PrevMountButtons;
            s.PrevMountButtons = now;
            if (busy) return;
            for (int i = 0; i < now.Length; i++)
                if (now[i] && !prev[i]) { ToggleP2Mount(s, MountFamilies[i]); return; }
        }

        private static void ToggleP2Mount(State s, string family)
        {
            int target;
            bool npc = false;
            if (FamilyOf(MountOf(s.Player2)) == family) target = 0;
            else if (s.NpcMount != 0 && FamilyOf(s.NpcMount) == family) { target = s.NpcMount; npc = true; }
            else target = OwnedMount(family);

            if (target < 0) { Sound(CueDisabled); return; }
            s.OnNpcMount = npc;
            SetP2Mount(s, target, true);
        }

        // La mejor montura de esa familia entre los instrumentos del grupo; -1 si no tiene ninguno.
        private static int OwnedMount(string family)
        {
            object party = SS_Party.GetValue(null);
            object data = SS_DataManager.GetValue(null);
            object owned = Party_Items.GetValue(party);
            var abilities = (Array)DM_Abilities.GetValue(data);
            int best = -1, bestRank = -1;
            foreach (object item in (IEnumerable)DM_Items.GetValue(data))
            {
                if (item == null || !(Item_AbilityID.GetValue(item) is int id)) continue;
                object ability = abilities.GetValue(id);
                if (ability == null) continue;
                int mount;
                if ((bool)HA_ContainsTag.Invoke(null, new[] { ability, TagSetMount }))
                    mount = (int)HA_GetTagValue1.Invoke(null, new[] { ability, TagSetMount });
                else if ((bool)HA_ContainsTag.Invoke(null, new[] { ability, TagMyQuintar }))
                    mount = MyQuintarMount(party);
                else continue;
                if (FamilyOf(mount) != family) continue;
                if ((int)Items_Quantity.Invoke(owned, new[] { item }) <= 0) continue;
                if (!(bool)HI_CanUse.Invoke(null, new[] { item, ability })) continue;
                int rank = MountRank(mount);
                if (rank > bestRank) { best = mount; bestRank = rank; }
            }
            return best;
        }

        private static int MountRank(int mount)
        {
            string name = Enum.GetName(TMountType, mount);
            if (name.EndsWith("Rental")) return 0;
            if (name.EndsWith("Default")) return 1;
            if (name.EndsWith("Gold") || name.EndsWith("Lava")) return 3;
            return 2;
        }

        private static int MyQuintarMount(object party)
        {
            object quest = Party_QuestState.GetValue(party);
            var quintars = (Array)Q_Quintars.GetValue(quest);
            int slot = (int)Q_ActiveSlot.GetValue(quest);
            if (slot < 0 || slot >= quintars.Length) return -1;
            object q = quintars.GetValue(slot);
            if (!(bool)MQ_IsPresent.GetValue(q) || (bool)MQ_IsNew.GetValue(q)) return -1;
            return Convert.ToInt32(((Array)CQ_mountTypes.GetValue(null)).GetValue(Convert.ToInt32(MQ_Type.GetValue(q))));
        }

        // Nadando o planeando, el P1 no tiene un punto seguro cerca: el P2 aparece junto a él
        // si su montura también puede estar ahí.
        private static bool CanJoinP1(State s, object p1e)
        {
            if ((bool)E_IsWet.GetValue(p1e))
                return !SwimDies.Equals(E_SwimType.GetValue(s.Entity2))
                    && (SwimDies.Equals(E_LavaType.GetValue(p1e)) || !SwimDies.Equals(E_LavaType.GetValue(s.Entity2)));
            return (float)E_GlideForce.GetValue(p1e) > -1f && (float)E_GlideForce.GetValue(s.Entity2) > -1f;
        }

        // ---------------- dibujo ----------------

        // El juego arma la imagen de jugador + montura en una textura compartida.
        // El P2 usa una propia para no pisar la del P1.
        private static void PreRender_Postfix(object __instance)
        {
            State s = S;
            if (s == null || s.Player2 == __instance) return;
            Guard(() =>
            {
                if (VF_player.GetValue(s.Field) != __instance || MountOf(s.Player2) == 0) return;
                if (s.Mesh2 == null) s.Mesh2 = Mesh_ctor.Invoke(null);
                WithP2Mesh(s, () => P_PreRender.Invoke(s.Player2, null));
            });
        }

        private static void WithP2Mesh(State s, Action draw)
        {
            if (s.Mesh2 == null) { draw(); return; }
            object mesh = CF_mountedMesh.GetValue(null);
            CF_mountedMesh.SetValue(null, s.Mesh2);
            try { draw(); }
            finally { CF_mountedMesh.SetValue(null, mesh); }
        }
    }
}
