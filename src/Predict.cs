using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace CrystalCoop
{
    // Online: el personaje propio se mueve al instante en la pantalla de cada uno.
    //
    // La partida "de verdad" es idéntica en las dos PCs y avanza con las entradas de los dos, así que lo que
    // aprieto ahora recién entra unos ticks después. Para no sentir esa demora, en cada tick se copia mi
    // personaje, se le aplican mis entradas que todavía no entraron, y esa copia es la que se dibuja y la que
    // sigue la cámara. La copia nunca escribe en la partida: ni posición, ni azar, ni objetos del mapa.
    internal static partial class Coop
    {
        private const int CAMERA_FOLLOW = 0; // CameraState.FollowPlayer
        private const int COLLIDES_TO = 1, COLLIDES_FROM = 2; // CollisionType

        private sealed class Prediction
        {
            public object World, Player, Entity, Engine, State;
            public Vector3 Visual;            // dónde se dibuja
            public Vector3 Error;             // corrección pendiente, se suaviza en unos ticks
            public Vector3[] Path = new Vector3[0]; // posiciones previstas para los próximos ticks
            public bool HasVisual;
            public object[] Cam;              // cámara propia (campos de VoxelField)
            public object Camera;             // Sang.Gfx.Camera propia
            public Vector3 CamBlend, CamOffset;
            public bool CamFollowing;
            public int Corrections;           // para las pruebas y el registro
            public float WorstCorrection;
        }

        private static Prediction Pred;

        private static FieldInfo[] CopyPlayer, CopyEntity, CopyAutoJump, VisualFields;
        private static FieldInfo P_autoJump, P_isMoveAction, E_Region, E_posPrev, E_PlayerCollision, E_NpcCollision, E_NextTick, E_GroundingEntity, E_Delta, E_Vel, E_IsSafeCoordDisabled;
        private static FieldInfo NT_NewBox, NT_NewPos, NT_NewGrounding, NT_IsSafeCoord, PE_npcs, FS_IndoorFlag, GS_Random;
        private static FieldInfo VF_cameraState, VF_cameraPosFrame, VF_cameraPosFramePrev, VF_cameraAngleFrame, VF_cameraDistanceFrame, VF_cameraRotationFrame, VF_cameraFov, VF_cameraFarClip;
        private static FieldInfo VF_cameraNudgeTarget, VF_cameraNudgeZoomTarget;
        private static MethodInfo VF_UpdateIndoor, VF_UpdateCamera, Cam_Set, Cam_Refresh;
        private static ConstructorInfo Cam_ctor;
        private static MethodInfo PE_PreSafety, PE_BoxCollision, PE_BoxCollisionDynamic, PE_FullMap, PE_PostSafety;
        private static MethodInfo E_VoxelInteractions, E_VoxelPrickly, E_VoxelSlide, E_ApplyForce, E_GroundingVertical, E_PostVoxel, E_ApplyNextTick, E_UpdateRegion;
        private static readonly Random PredRandom = new Random();

        private static void InstallPredict(Assembly game, Harmony h)
        {
            Type T(string n) => game.GetType(n, true);
            Type tAuto = T("Sang.Field.PhysicsEntityAutoJump");
            Type tNext = T("Sang.Field.PhysicsEntityNextTick");
            Type tBox = T("Sang.Common.Boxf");
            Type tCamera = T("Sang.Gfx.Camera");

            CopyPlayer = InstanceFields(TPlayer, "Entity", "_moveOrder", "_autoJump");
            CopyEntity = InstanceFields(TPhysicsEntity, "NextTick", "Region", "_world", "_resolver");
            CopyAutoJump = InstanceFields(tAuto, "_entity", "TempNextTick");
            var visual = new List<FieldInfo>();
            foreach (FieldInfo f in InstanceFields(TVoxelField, "_camera", "_cameraPosAnimCurve"))
                if (f.Name.StartsWith("_camera") || f.Name.StartsWith("_indoor") || f.Name == "_isUnderwater" || f.Name == "_previousIsUnderwater") visual.Add(f);
            VisualFields = visual.ToArray();

            P_autoJump = F(TPlayer, "_autoJump");
            P_isMoveAction = F(TPlayer, "_isMoveActionActive");
            E_Region = F(TPhysicsEntity, "Region");
            E_posPrev = F(TPhysicsEntity, "_posPrev");
            E_PlayerCollision = F(TPhysicsEntity, "PlayerCollision");
            E_NpcCollision = F(TPhysicsEntity, "NpcCollision");
            E_NextTick = F(TPhysicsEntity, "NextTick");
            E_GroundingEntity = F(TPhysicsEntity, "GroundingEntity");
            E_Delta = F(TPhysicsEntity, "Delta");
            E_Vel = F(TPhysicsEntity, "Vel");
            E_IsSafeCoordDisabled = F(TPhysicsEntity, "IsSafeCoordDisabled");
            NT_NewBox = F(tNext, "NewBox");
            NT_NewPos = F(tNext, "NewPos");
            NT_NewGrounding = F(tNext, "NewGroundingEntity");
            NT_IsSafeCoord = F(tNext, "IsSafeCoord");
            PE_npcs = F(TPhysicsEngine, "_npcs");
            FS_IndoorFlag = F(T("Sang.Field.FieldState"), "IndoorFlag");
            GS_Random = F(T("Sang.GameSystem"), "Random");

            VF_cameraState = F(TVoxelField, "_cameraState");
            VF_cameraPosFrame = F(TVoxelField, "_cameraPosFrame");
            VF_cameraPosFramePrev = F(TVoxelField, "_cameraPosFramePrev");
            VF_cameraAngleFrame = F(TVoxelField, "_cameraAngleFrame");
            VF_cameraDistanceFrame = F(TVoxelField, "_cameraDistanceFrame");
            VF_cameraRotationFrame = F(TVoxelField, "_cameraRotationFrame");
            VF_cameraFov = F(TVoxelField, "_cameraFov");
            VF_cameraFarClip = F(TVoxelField, "_cameraFarClip");
            VF_cameraNudgeTarget = F(TVoxelField, "_cameraNudgeTarget");
            VF_cameraNudgeZoomTarget = F(TVoxelField, "_cameraNudgeZoomTarget");
            VF_UpdateIndoor = M(TVoxelField, "UpdateIndoor");
            VF_UpdateCamera = M(TVoxelField, "UpdateCamera");
            Cam_ctor = AccessTools.Constructor(tCamera, Type.EmptyTypes) ?? throw Missing("Camera()");
            Cam_Set = M(tCamera, "Set", typeof(Vector3), typeof(float), typeof(float), typeof(float), typeof(float), typeof(float));
            Cam_Refresh = M(tCamera, "Refresh");

            PE_PreSafety = M(TPhysicsEngine, "ApplyPreCollisionSafety", TPhysicsEntity);
            PE_BoxCollision = M(TPhysicsEngine, "ApplyBoxCollision", TPhysicsEntity, tBox.MakeByRefType(), TPhysicsEntity, typeof(bool));
            PE_BoxCollisionDynamic = M(TPhysicsEngine, "ApplyBoxCollisionDynamic", TPhysicsEntity, tBox.MakeByRefType(), TPhysicsEntity);
            PE_FullMap = M(TPhysicsEngine, "ApplyFullMapCollision", TPhysicsEntity);
            PE_PostSafety = M(TPhysicsEngine, "ApplyPostCollisionSafety", TPhysicsEntity);
            E_VoxelInteractions = M(TPhysicsEntity, "ApplyVoxelInteractions");
            E_VoxelPrickly = M(TPhysicsEntity, "ApplyVoxelPrickly", typeof(Vector3));
            E_VoxelSlide = M(TPhysicsEntity, "ApplyVoxelSlide");
            E_ApplyForce = M(TPhysicsEntity, "ApplyForce");
            E_GroundingVertical = M(TPhysicsEntity, "ApplyGroundingEntityVerticalMovement");
            E_PostVoxel = M(TPhysicsEntity, "ApplyPostVoxelInteractions");
            E_ApplyNextTick = M(TPhysicsEntity, "ApplyNextTick");
            E_UpdateRegion = M(TPhysicsEntity, "UpdateRegion");

            h.Patch(OnlyMethod(TVoxelField, "Render"), prefix: HM(nameof(FieldRender_Prefix)), finalizer: HM(nameof(FieldRender_Finalizer)));
        }

        private static FieldInfo[] InstanceFields(Type t, params string[] except)
        {
            var l = new List<FieldInfo>();
            foreach (FieldInfo f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                if (Array.IndexOf(except, f.Name) < 0) l.Add(f);
            return l.ToArray();
        }

        // Calcula dónde está ya el personaje propio. "pending" son mis entradas que todavía no entraron a la partida.
        private static void UpdatePrediction(object field, object world, object source, bool isP1, bool canMove, IList<Frame> pending)
        {
            Prediction p = Pred;
            if (p == null || p.World != world)
            {
                object type = P_sMountType.GetValue(null), riding = P_sIsRiding.GetValue(null);
                p = Pred = new Prediction { World = world, Player = P_ctor.Invoke(new[] { world }) };
                p.Entity = P_Entity.GetValue(p.Player);
                p.Engine = PE_ctor.Invoke(null);
                PE_SetPlayer.Invoke(p.Engine, new[] { p.Entity });
                P_sMountType.SetValue(null, type);
                P_sIsRiding.SetValue(null, riding);
            }

            object src = P_Entity.GetValue(source);
            CopyPlayerState(source, src, p);
            Vector3 confirmed = (Vector3)E_Pos.GetValue(src);
            bool move = canMove && pending.Count > 0 && !(bool)P_isMoveAction.GetValue(source) && !(bool)E_IsPaused.GetValue(src);

            Vector3[] old = p.Path;
            int n = move ? pending.Count : 0;
            var path = new Vector3[n + 1];
            path[0] = confirmed;
            object random = GS_Random.GetValue(null);
            GS_Random.SetValue(null, PredRandom); // la copia no puede gastar números de la partida
            try
            {
                object mainEngine = VF_physicsEngine.GetValue(field);
                object state = p.State ?? (p.State = NewInputState());
                float rotation = (float)VF_cameraRotation.GetValue(field);
                bool stopped = false;
                for (int i = 0; i < n; i++)
                {
                    Frame f = pending[i];
                    // El P1 abre menús con estos botones: a partir de ahí el juego deja de moverlo.
                    if (isP1 && (f.Has(INPUT_MENU) || f.Has(IN_QUICK_USE) || f.Has(IN_MAP))) stopped = true;
                    if (!stopped)
                    {
                        FillState(state, f);
                        P_UpdateInput.Invoke(p.Player, new[] { state, rotation, Matrix.Identity });
                        P_UpdateAutoJump.Invoke(p.Player, new[] { p.Engine, (object)false });
                        P_Update.Invoke(p.Player, null);
                        PredictPhysics(p, mainEngine, isP1);
                    }
                    path[i + 1] = (Vector3)E_Pos.GetValue(p.Entity);
                }
            }
            finally { GS_Random.SetValue(null, random); }

            // Si lo previsto cambió respecto del tick anterior (un NPC se cruzó, empezó un diálogo...),
            // la diferencia se corrige de a poco en vez de dar un salto.
            Vector3 target = path[n];
            if (p.HasVisual)
            {
                // El camino viejo empezaba un tick antes: su último punto es el anteúltimo del nuevo.
                int last = old.Length - 1;
                Vector3 miss = last > 0 ? old[last] - path[Math.Min(last - 1, n)] : old[last] - path[n > 0 ? n - 1 : 0];
                if (last == 0 && n == 0) miss = Vector3.Zero;
                if (miss.LengthSquared() > 1e-8f)
                {
                    p.Error += miss;
                    p.Corrections++;
                    p.WorstCorrection = Math.Max(p.WorstCorrection, miss.Length());
                }
                p.Error *= 0.8f;
                if (p.Error.LengthSquared() < 1e-6f || p.Error.LengthSquared() > 9f) p.Error = Vector3.Zero;
            }
            Vector3 visual = target + p.Error;
            E_posPrev.SetValue(p.Entity, p.HasVisual && Vector3.DistanceSquared(p.Visual, visual) < 9f ? p.Visual : visual);
            E_Pos.SetValue(p.Entity, visual);
            p.Path = path;
            p.Visual = visual;
            p.HasVisual = true;
        }

        private static void CopyPlayerState(object source, object srcEntity, Prediction p)
        {
            foreach (FieldInfo f in CopyPlayer) f.SetValue(p.Player, f.GetValue(source));
            foreach (FieldInfo f in CopyEntity) f.SetValue(p.Entity, f.GetValue(srcEntity));
            Array.Copy((Array)E_Region.GetValue(srcEntity), (Array)E_Region.GetValue(p.Entity), 27);
            object a = P_autoJump.GetValue(source), b = P_autoJump.GetValue(p.Player);
            foreach (FieldInfo f in CopyAutoJump) f.SetValue(b, f.GetValue(a));
        }

        // La parte de PhysicsEngine.UpdateTick que mueve al jugador, sin sonidos ni partículas y sin tocar
        // a los demás objetos (UpdateTick también mueve NPCs y actualiza puertas, carteles, etc.).
        private static void PredictPhysics(Prediction p, object mainEngine, bool withNpcs)
        {
            object e = p.Entity, engine = p.Engine;
            if (!(bool)E_IsInWorldBuffer.GetValue(e)) { E_UpdateRegion.Invoke(e, null); return; }
            object[] self = { e };
            PE_PreSafety.Invoke(engine, self);
            E_VoxelInteractions.Invoke(e, null);
            E_VoxelPrickly.Invoke(e, new object[] { new Vector3(0f, -100000f, 0f) }); // lejos de todo: no suena
            E_VoxelSlide.Invoke(e, null);
            E_ApplyForce.Invoke(e, null);

            object next = E_NextTick.GetValue(e);
            if (withNpcs && (Convert.ToInt32(E_NpcCollision.GetValue(e)) & COLLIDES_TO) != 0)
            {
                var near = new List<object>();
                foreach (object npc in (IList)PE_npcs.GetValue(mainEngine))
                    if (CollidesFrom(E_PlayerCollision.GetValue(npc)) && Touches(next, npc)) near.Add(npc);
                Vector3 pos = (Vector3)E_Pos.GetValue(e);
                for (int j = 1; j < near.Count; j++) // mismo orden que el juego: del más cercano al más lejano
                {
                    object cur = near[j];
                    float d = Vector3.DistanceSquared(pos, (Vector3)E_Pos.GetValue(cur));
                    int k = j - 1;
                    for (; k >= 0 && Vector3.DistanceSquared(pos, (Vector3)E_Pos.GetValue(near[k])) > d; k--) near[k + 1] = near[k];
                    near[k + 1] = cur;
                }
                foreach (object npc in near) PE_BoxCollisionDynamic.Invoke(engine, new[] { e, E_Box.GetValue(npc), npc });
            }
            foreach (object door in (IList)PE_doors.GetValue(mainEngine))
                if (CollidesFrom(E_PlayerCollision.GetValue(door)) && Touches(next, door)) PE_BoxCollision.Invoke(engine, new[] { e, E_Box.GetValue(door), door, false });
            foreach (FieldInfo list in new[] { PE_signs, PE_homePoints, PE_treasures, PE_crystals })
                foreach (object o in (IList)list.GetValue(mainEngine))
                    if (Touches(next, o)) PE_BoxCollision.Invoke(engine, new[] { e, E_Box.GetValue(o), o, false });

            // Sobre una plataforma móvil no se suma su avance: la plataforma se dibuja en su lugar confirmado
            // y el jugador tiene que quedar quieto respecto de ella.
            object newGround = NT_NewGrounding.GetValue(next), ground = E_GroundingEntity.GetValue(e);
            Vector3 vel = (Vector3)E_Vel.GetValue(e);
            if (newGround != null && ground == null)
            {
                var d = (Vector3)E_Delta.GetValue(newGround);
                E_Vel.SetValue(e, new Vector3(vel.X - d.X, vel.Y, vel.Z - d.Z));
            }
            else if (newGround == null && ground != null)
            {
                var d = (Vector3)E_Delta.GetValue(ground);
                E_Vel.SetValue(e, new Vector3(vel.X + d.X, vel.Y, vel.Z + d.Z));
            }
            E_GroundingVertical.Invoke(e, null);
            PE_FullMap.Invoke(engine, self);
            PE_PostSafety.Invoke(engine, self);
            E_PostVoxel.Invoke(e, null);
            if ((bool)NT_IsSafeCoord.GetValue(next) && (!(bool)E_IsInControl.GetValue(e) || (bool)E_IsSafeCoordDisabled.GetValue(e))) NT_IsSafeCoord.SetValue(next, false);
            E_ApplyNextTick.Invoke(e, null);
            E_UpdateRegion.Invoke(e, null);
        }

        private static bool CollidesFrom(object collision) => (Convert.ToInt32(collision) & COLLIDES_FROM) != 0;

        private static bool Touches(object nextTick, object other) =>
            (bool)E_IsInWorldBuffer.GetValue(other) && Overlap(NT_NewBox.GetValue(nextTick), E_Box.GetValue(other));

        // ---------------- cámara propia ----------------

        private static object[] ReadFields(object o, FieldInfo[] fields)
        {
            var v = new object[fields.Length];
            for (int i = 0; i < v.Length; i++) v[i] = fields[i].GetValue(o);
            return v;
        }

        private static void WriteFields(object o, FieldInfo[] fields, object[] v)
        {
            for (int i = 0; i < v.Length; i++) fields[i].SetValue(o, v[i]);
        }

        // La cámara de la partida sigue al P1 y es igual en las dos PCs (el juego la consulta en eventos).
        // La que se ve es otra, que sigue al personaje propio. En las escenas las dos coinciden.
        private static void UpdateVisualCamera(object field, Frame latest)
        {
            Prediction p = Pred;
            object[] real = ReadFields(field, VisualFields);
            bool follow = Convert.ToInt32(VF_cameraState.GetValue(field)) == CAMERA_FOLLOW;
            if (!follow || p.Cam == null)
            {
                p.Cam = real;
                p.CamFollowing = false;
                if (p.Camera == null) p.Camera = Cam_ctor.Invoke(null);
                if (!follow) return;
            }

            object player = VF_player.GetValue(field), camera = VF_camera.GetValue(field);
            object state = SS_FieldState.GetValue(null);
            object indoorFlag = FS_IndoorFlag.GetValue(state);
            var before = (Vector3)p.Cam[Array.IndexOf(VisualFields, VF_cameraPosFrame)];
            try
            {
                WriteFields(field, VisualFields, p.Cam);
                VF_player.SetValue(field, p.Player);
                VF_camera.SetValue(field, p.Camera);
                VF_cameraState.SetValue(field, Enum.ToObject(VF_cameraState.FieldType, CAMERA_FOLLOW));
                bool left = latest.Has(14), right = latest.Has(15);
                VF_cameraNudgeTarget.SetValue(field, (right ? 1f : 0f) - (left ? 1f : 0f));
                VF_cameraNudgeZoomTarget.SetValue(field, left || right ? 1f : 0f);
                VF_UpdateIndoor.Invoke(field, null);
                VF_UpdateCamera.Invoke(field, null);

                var now = (Vector3)VF_cameraPosFrame.GetValue(field);
                if (!p.CamFollowing) p.CamBlend = before - now; // al volver de una escena, acercarse de a poco
                p.CamFollowing = true;
                if (p.CamBlend.LengthSquared() > 400f || p.CamBlend.LengthSquared() < 1e-6f) p.CamBlend = Vector3.Zero;
                p.CamBlend *= 0.9f;
                p.CamOffset = p.CamBlend;
                if (Vector3.DistanceSquared(now, before) > 100f && p.CamBlend == Vector3.Zero) VF_cameraPosFramePrev.SetValue(field, now); // teletransporte
                p.Cam = ReadFields(field, VisualFields);
            }
            finally
            {
                WriteFields(field, VisualFields, real);
                VF_player.SetValue(field, player);
                VF_camera.SetValue(field, camera);
                FS_IndoorFlag.SetValue(state, indoorFlag);
            }
        }

        // La cámara de la partida se recalcula acá porque el juego lo hace al dibujar, que en cada PC pasa a otro ritmo.
        private static void SetSharedCamera(object field)
        {
            object c = VF_camera.GetValue(field);
            Cam_Set.Invoke(c, new[] { VF_cameraPosFrame.GetValue(field), VF_cameraAngleFrame.GetValue(field), VF_cameraDistanceFrame.GetValue(field),
                VF_cameraRotationFrame.GetValue(field), VF_cameraFov.GetValue(field), VF_cameraFarClip.GetValue(field) });
            Cam_Refresh.Invoke(c, null);
        }

        // ---------------- dibujo ----------------

        private sealed class RenderSwap { public object[] Fields; public object Player, Camera, Player2, Entity2; }

        // Mientras se dibuja, el personaje y la cámara propios reemplazan a los de la partida.
        private static void FieldRender_Prefix(object __instance, out object __state)
        {
            __state = null;
            State s = S;
            Prediction p = Pred;
            if (!Online.Running || s == null || s.Field != __instance || p == null || p.Cam == null || p.World != s.World) return;
            var r = new RenderSwap
            {
                Fields = ReadFields(__instance, VisualFields), Player = VF_player.GetValue(__instance), Camera = VF_camera.GetValue(__instance),
                Player2 = s.Player2, Entity2 = s.Entity2
            };
            __state = r;
            WriteFields(__instance, VisualFields, p.Cam);
            VF_camera.SetValue(__instance, p.Camera);
            if (p.CamFollowing && p.CamOffset != Vector3.Zero)
            {
                VF_cameraPosFrame.SetValue(__instance, (Vector3)VF_cameraPosFrame.GetValue(__instance) + p.CamOffset);
                VF_cameraPosFramePrev.SetValue(__instance, (Vector3)VF_cameraPosFramePrev.GetValue(__instance) + p.CamOffset / 0.9f);
            }
            if (Online.LocalPlayer == 1) VF_player.SetValue(__instance, p.Player);
            else { s.Player2 = p.Player; s.Entity2 = p.Entity; }
        }

        private static void FieldRender_Finalizer(object __instance, object __state)
        {
            if (!(__state is RenderSwap r)) return;
            WriteFields(__instance, VisualFields, r.Fields);
            VF_player.SetValue(__instance, r.Player);
            VF_camera.SetValue(__instance, r.Camera);
            State s = S;
            if (s != null) { s.Player2 = r.Player2; s.Entity2 = r.Entity2; }
        }
    }
}
