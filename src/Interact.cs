using System;
using System.Collections;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace CrystalCoop
{
    // Interacción del P2 con el mundo: puertas que se abren al tocarlas y botón de acción
    // (NPCs, carteles, cofres, puntos de hogar, cristales y puertas con llave).
    // Replica solo esa parte de EntityActionProcessor.CheckForActions, usando la hitbox del P2.
    internal static partial class Coop
    {
        private static Type TEap, TEntityAction, TEntityDoor, TEntityNpc, TEntitySign, TEntityHomePoint, TEntityTreasure, TEntityCrystal;
        private static FieldInfo EAP_entityManager, EAP_actionPool, P_ActionButtonHitbox, P_IsAttemptingAction, E_Box, EB_Entity;
        private static FieldInfo EM_Sparks, Spark_IsTriggered, Spark_IsEscaped;
        private static MethodInfo EA_SetupSpark;
        private static FieldInfo EM_Npcs, EM_Signs, EM_HomePoints, EM_Treasures, EM_Crystals, EM_Doors;
        private static FieldInfo NPC_Pages, Page_IsValid, Page_IsRunning, Door_IsOpen, Door_IsLocked;
        private static FieldInfo PE_doors, PE_signs, PE_homePoints, PE_treasures, PE_crystals;
        private static FieldInfo B_XNeg, B_YNeg, B_ZNeg, B_XPos, B_YPos, B_ZPos;
        private static MethodInfo EAP_GetPooledAction, EAP_QueueAction, Door_CanClose;
        private static MethodInfo EA_SetupNpc, EA_SetupSign, EA_SetupHomePoint, EA_SetupTreasure, EA_SetupCrystal, EA_SetupDoor;
        private static object TriggerPlayerAction;
        private static bool _inCanClose;

        private static void InstallInteract(Assembly game, Harmony h)
        {
            Type T(string n) => game.GetType(n, true);
            TEap = T("Sang.Field.EntityAction.EntityActionProcessor");
            TEntityAction = T("Sang.Field.EntityAction.EntityAction");
            TEntityDoor = T("Sang.Field.Entity.EntityDoor");
            TEntityNpc = T("Sang.Field.Entity.EntityNpc");
            TEntitySign = T("Sang.Field.Entity.EntitySign");
            TEntityHomePoint = T("Sang.Field.Entity.EntityHomePoint");
            TEntityTreasure = T("Sang.Field.Entity.EntityTreasure");
            TEntityCrystal = T("Sang.Field.Entity.EntityCrystal");
            Type tEntityBase = T("Sang.Field.Entity.EntityBase");
            Type tEntityManager = T("Sang.Field.Entity.EntityManager");
            Type tPage = T("Sang.Field.Entity.EntityNpcPage");
            Type tBoxf = T("Sang.Common.Boxf");
            Type tTrigger = T("Sang.SangEntity.SangEntityEnums.SangEntityNpcTriggerType");

            EAP_entityManager = F(TEap, "_entityManager");
            EAP_actionPool = F(TEap, "_actionPool");
            EAP_GetPooledAction = M(TEap, "GetPooledAction");
            EAP_QueueAction = M(TEap, "QueueAction", TEntityAction);
            P_ActionButtonHitbox = F(TPlayer, "ActionButtonHitbox");
            P_IsAttemptingAction = F(TPlayer, "IsAttemptingAction");
            E_Box = F(TPhysicsEntity, "Box");
            EB_Entity = F(tEntityBase, "Entity");
            EM_Npcs = F(tEntityManager, "Npcs");
            EM_Signs = F(tEntityManager, "Signs");
            EM_HomePoints = F(tEntityManager, "HomePoints");
            EM_Treasures = F(tEntityManager, "Treasures");
            EM_Crystals = F(tEntityManager, "Crystals");
            EM_Doors = F(tEntityManager, "Doors");
            EM_Sparks = F(tEntityManager, "Sparks");
            Type tSpark = game.GetType("Sang.Field.Entity.EntitySpark", true);
            Spark_IsTriggered = F(tSpark, "IsTriggered");
            Spark_IsEscaped = F(tSpark, "IsEscaped");
            EA_SetupSpark = M(TEntityAction, "Setup", tSpark);
            NPC_Pages = F(TEntityNpc, "Pages");
            Page_IsValid = F(tPage, "IsValid");
            Page_IsRunning = F(tPage, "IsRunning");
            Door_IsOpen = F(TEntityDoor, "IsOpen");
            Door_IsLocked = F(TEntityDoor, "IsLocked");
            Door_CanClose = M(TEntityDoor, "CanClose", TPhysicsEntity);
            PE_doors = F(TPhysicsEngine, "_doors");
            PE_signs = F(TPhysicsEngine, "_signs");
            PE_homePoints = F(TPhysicsEngine, "_homePoints");
            PE_treasures = F(TPhysicsEngine, "_treasures");
            PE_crystals = F(TPhysicsEngine, "_crystals");
            B_XNeg = F(tBoxf, "XNeg"); B_YNeg = F(tBoxf, "YNeg"); B_ZNeg = F(tBoxf, "ZNeg");
            B_XPos = F(tBoxf, "XPos"); B_YPos = F(tBoxf, "YPos"); B_ZPos = F(tBoxf, "ZPos");

            TriggerPlayerAction = Enum.Parse(tTrigger, "PlayerAction");
            EA_SetupNpc = M(TEntityAction, "Setup", TEntityNpc, tTrigger);
            EA_SetupSign = M(TEntityAction, "Setup", TEntitySign);
            EA_SetupHomePoint = M(TEntityAction, "Setup", TEntityHomePoint);
            EA_SetupTreasure = M(TEntityAction, "Setup", TEntityTreasure);
            EA_SetupCrystal = M(TEntityAction, "Setup", TEntityCrystal);
            EA_SetupDoor = M(TEntityAction, "Setup", TEntityDoor, typeof(bool), typeof(bool), typeof(bool));

            Post(h, M(TEap, "CheckForActions"), nameof(CheckForActions_Postfix));
            Post(h, Door_CanClose, nameof(DoorCanClose_Postfix));
        }

        // El motor de física del P2 comparte las listas de objetos fijos del juego
        // (puertas, carteles, puntos de hogar, cofres y cristales), así choca con ellos.
        // Los NPCs y enemigos no se comparten porque el motor también los mueve.
        private static void ShareStaticColliders(object mainEngine, object engine2)
        {
            foreach (FieldInfo f in new[] { PE_doors, PE_signs, PE_homePoints, PE_treasures, PE_crystals })
                f.SetValue(engine2, f.GetValue(mainEngine));
        }

        // Una puerta no se cierra mientras el P2 esté adentro.
        private static void DoorCanClose_Postfix(object __instance, object entity, ref bool __result)
        {
            if (!__result || _inCanClose) return;
            State s = S;
            if (s == null || s.Entity2 == null || entity == s.Entity2) return;
            try
            {
                _inCanClose = true;
                __result = (bool)Door_CanClose.Invoke(__instance, new[] { s.Entity2 });
            }
            catch (Exception e) { LogOnce(e); }
            finally { _inCanClose = false; }
        }

        private static void CheckForActions_Postfix(object __instance)
        {
            State s = S;
            if (s == null || s.Player2 == null || unchecked(Environment.TickCount - s.LastUpdateTick) > 500) return;
            Guard(() =>
            {
                if (VF_eap.GetValue(s.Field) != __instance) return;
                if ((bool)EAP_IsBusy.GetValue(__instance)) return;
                object em = EAP_entityManager.GetValue(__instance);
                object box2 = E_Box.GetValue(s.Entity2);

                // Llamas de enemigos que toca el P2: empieza el combate, igual que con el P1 (misma distancia).
                Vector3 p2pos = (Vector3)E_Pos.GetValue(s.Entity2);
                foreach (object spark in (IList)EM_Sparks.GetValue(em))
                {
                    if ((bool)Spark_IsTriggered.GetValue(spark) || (bool)Spark_IsEscaped.GetValue(spark)) continue;
                    if (Vector3.Distance(p2pos, (Vector3)E_Pos.GetValue(EB_Entity.GetValue(spark))) > 0.4f) continue;
                    object action = EAP_GetPooledAction.Invoke(__instance, null);
                    EA_SetupSpark.Invoke(action, new[] { spark });
                    EAP_QueueAction.Invoke(__instance, new[] { action });
                    Log.Write("P2 toca una llama: empieza el combate.");
                    return;
                }

                // Botón de acción del P2.
                if ((bool)P_IsAttemptingAction.GetValue(s.Player2))
                {
                    P_IsAttemptingAction.SetValue(s.Player2, false);
                    object hit = P_ActionButtonHitbox.GetValue(s.Player2);
                    Vector3 pos2 = (Vector3)E_Pos.GetValue(s.Entity2);
                    object best = null;
                    float bestDist = float.MaxValue;
                    void Consider(object ent)
                    {
                        object pe = EB_Entity.GetValue(ent);
                        if (!Overlap(hit, E_Box.GetValue(pe))) return;
                        float d = Vector3.DistanceSquared(pos2, (Vector3)E_Pos.GetValue(pe));
                        if (d < bestDist) { bestDist = d; best = ent; }
                    }
                    foreach (object npc in (IList)EM_Npcs.GetValue(em))
                    {
                        object page0 = ((Array)NPC_Pages.GetValue(npc)).GetValue(0);
                        if ((bool)Page_IsValid.GetValue(page0) && !(bool)Page_IsRunning.GetValue(page0)) Consider(npc);
                    }
                    foreach (object e in (IList)EM_Signs.GetValue(em)) Consider(e);
                    foreach (object e in (IList)EM_HomePoints.GetValue(em)) Consider(e);
                    foreach (object e in (IList)EM_Treasures.GetValue(em)) Consider(e);
                    foreach (object e in (IList)EM_Crystals.GetValue(em)) Consider(e);
                    foreach (object e in (IList)EM_Doors.GetValue(em))
                        if ((bool)Door_IsLocked.GetValue(e)) Consider(e);

                    if (best != null)
                    {
                        object action = EAP_GetPooledAction.Invoke(__instance, null);
                        if (TEntityNpc.IsInstanceOfType(best)) EA_SetupNpc.Invoke(action, new[] { best, TriggerPlayerAction });
                        else if (TEntitySign.IsInstanceOfType(best)) EA_SetupSign.Invoke(action, new[] { best });
                        else if (TEntityHomePoint.IsInstanceOfType(best)) EA_SetupHomePoint.Invoke(action, new[] { best });
                        else if (TEntityTreasure.IsInstanceOfType(best)) EA_SetupTreasure.Invoke(action, new[] { best });
                        else if (TEntityCrystal.IsInstanceOfType(best)) EA_SetupCrystal.Invoke(action, new[] { best });
                        else if (TEntityDoor.IsInstanceOfType(best)) EA_SetupDoor.Invoke(action, new[] { best, (object)false, false, true });
                        EAP_QueueAction.Invoke(__instance, new[] { action });
                        Log.Write("P2 interactúa con " + best.GetType().Name + ".");
                        return;
                    }
                }

                // Puertas cerradas que el P2 toca: se abren, igual que con el P1.
                foreach (object door in (IList)EM_Doors.GetValue(em))
                {
                    if ((bool)Door_IsOpen.GetValue(door)) continue;
                    if (!Overlap(box2, E_Box.GetValue(EB_Entity.GetValue(door)))) continue;
                    object action = EAP_GetPooledAction.Invoke(__instance, null);
                    EA_SetupDoor.Invoke(action, new[] { door, (object)true, false, false });
                    EAP_QueueAction.Invoke(__instance, new[] { action });
                    return;
                }
            });
        }

        // Misma prueba que Boxf.TestPartialOverlap del juego.
        private static bool Overlap(object a, object b)
        {
            return (float)B_XPos.GetValue(b) >= (float)B_XNeg.GetValue(a) && (float)B_XNeg.GetValue(b) <= (float)B_XPos.GetValue(a)
                && (float)B_YPos.GetValue(b) >= (float)B_YNeg.GetValue(a) && (float)B_YNeg.GetValue(b) <= (float)B_YPos.GetValue(a)
                && (float)B_ZPos.GetValue(b) >= (float)B_ZNeg.GetValue(a) && (float)B_ZNeg.GetValue(b) <= (float)B_ZPos.GetValue(a);
        }
    }
}
