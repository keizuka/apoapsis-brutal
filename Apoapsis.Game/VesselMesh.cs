using Apoapsis.Core;
using Apoapsis.Render;

namespace Apoapsis.Game;

/// <summary>
/// Maillage d'un vaisseau à partir de ses pièces, reconstruit chaque frame en km
/// relatifs à la caméra : troncs de cône (réservoirs, moteurs, coiffes) et boîtes
/// (ailes, structures), aux couleurs du catalogue, plus une flamme émissive sous
/// chaque moteur qui pousse.
///
/// Repère : <see cref="Part.Position"/> est le centre de la pièce dans le repère
/// du vaisseau (axe +Y = nez) ; le vaisseau est placé à son centre de masse.
/// </summary>
public static class VesselMesh
{
    private const int Segments = 20;

    /// <summary>Ajoute <paramref name="vessel"/> à la scène ; <paramref name="vesselAbs"/> est son centre de masse.</summary>
    /// <summary>Vaisseau dont on occupe la tête du pilote (vue intérieure) : son pilote n'est pas dessiné.</summary>
    public static Vessel? HidePilotOf;

    /// <summary>Coque de la pièce habitée (vue intérieure) : masquée, sinon elle cache l'habitacle.</summary>
    public static Part? HideHullOf;

    /// <summary>Le train est à quai, portes ouvertes (posé par le jeu).</summary>
    public static Func<Vessel, bool>? DoorsOpen;

    /// <summary>Astronaute vu à la première personne : son propre scaphandre n'est pas dessiné.</summary>
    public static Vessel? HideSuitOf;

    /// <summary>Au-delà de cette distance (m), un personnage est dessiné au repos, sans animation.</summary>
    public const double FarFigure = 60.0;

    public static void Append(Vessel vessel, DVec3 vesselAbs, DVec3 camPos, SceneView scene)
    {
        var origin = vesselAbs - camPos;
        var com = vessel.CenterOfMassLocal;
        var thrusting = vessel.ActiveEngines.Select(e => e.Part).ToHashSet();

        AddPlasma(vessel, origin, scene);

        // Gouvernes découpées dans le modèle d'une autre pièce (élevons de l'orbiteur).
        Part? host = null;
        List<Part>? cuts = null;
        (PartModel Base, Models.CutPiece[] Pieces)? split = null;
        foreach (var part in vessel.Parts)
            if (part.ModelCut is { } k && part.Hidden)
            {
                host ??= vessel.Parts.FirstOrDefault(p => p.Id == k.Host);
                if (host is not null && host.Id == k.Host)
                    (cuts ??= []).Add(part);
            }
        if (host is not null && cuts is not null)
            split = Models.ModelCuts.Split(host, cuts);

        foreach (var part in vessel.Parts)
        {
            if (split is { } sp && cuts!.IndexOf(part) is var ci and >= 0)
            {
                var piece = sp.Pieces[ci];
                var deflection = (part.Module<AeroSurfaceModule>()?.Deflection ?? 0.0) + DebugDeflection;
                var hinge = origin + vessel.Attitude.Rotate(part.Position + part.Rotation.Rotate(piece.Hinge) - com);
                if (piece.PlusZ is { } plus && piece.MinusZ is { } minus)
                {
                    // Aérofrein : les deux volets s'écartent symétriquement (49° chacun au plus).
                    var spread = (DebugSpeedBrake ?? vessel.SpeedBrake) * 49.3 * Math.PI / 180.0;
                    AddModel(scene, plus, hinge, vessel.Attitude * part.Rotation * DQuat.FromAxisAngle(piece.Axis, deflection + spread), Glow(part), part.Rotation);
                    AddModel(scene, minus, hinge, vessel.Attitude * part.Rotation * DQuat.FromAxisAngle(piece.Axis, deflection - spread), Glow(part), part.Rotation);
                    continue;
                }
                var qp = vessel.Attitude * part.Rotation * DQuat.FromAxisAngle(piece.Axis, deflection);
                AddModel(scene, piece.Model, hinge, qp, Glow(part), part.Rotation);
                continue;
            }
            if (part.Shielded)
                continue; // caché sous une coiffe
            var q = vessel.Attitude * part.Rotation;
            // Module posé seul au sol : son bâtiment (dalle, hall, réservoirs) plutôt que la pièce empilable de l'atelier.
            var building = PartModel.BuildingOf(vessel, part);
            var model = building ?? PartModel.For(part);
            var imported = building is null ? Models.ModelLibrary.ForPart(part) : null;
            var suit = part.Id == "astronaute" ? Models.SkinnedModel.For(vessel.Avatar ?? part) ?? Models.SkinnedModel.For(part) : null;
            var wheel = part.Module<WheelModule>();
            var control = part.Module<AeroSurfaceModule>();
            if (control is { IsControl: true } && model.ControlSurface is null)
                q *= DQuat.FromAxisAngle(DVec3.UnitX, control.Deflection); // gouverne braquée
            var center = origin + vessel.Attitude.Rotate(part.Position - com);
            // Coiffe : la base et sa coque entière, ou une demi-coque larguée seule.
            if (part.Module<FairingModule>() is { } fairing)
            {
                if (fairing.Half == 0)
                    AddModel(scene, PartModel.For(part), center, q, Glow(part), part.Rotation);
                if (!fairing.Deployed || fairing.Half != 0)
                    AddModel(scene, PartModel.Fairing(fairing, part), center, q, Glow(part), part.Rotation);
                continue;
            }

            // Modèle glTF de la pièce s'il existe ; une pièce cachée (couverte par le modèle
            // d'une autre) n'est pas dessinée mais garde ses flammes.
            if (!part.Hidden && part != HideHullOf && !(part.HideRetracted && wheel is { Extension: <= 0.02 })
                && !(part.Id == "astronaute" && vessel == HideSuitOf))
            {
                // Un train importé forme déjà la jambe et ses roues : le modèle procédural
                // resterait superposé. Une fois complètement rentré on garde seulement le
                // petit logement de la pièce.
                var jointedModel = part.ModelJoints.Count > 0;
                var visual = wheel is { Extension: <= 0.02 } && !jointedModel ? model : imported ?? model;
                // Train importé : il coulisse dans son puits pendant la sortie et la rentrée
                // (la jambe sort selon +X de la pièce).
                var drawAt = center;
                if (wheel is { Extension: < 1.0 } && imported is not null && visual == imported && !jointedModel)
                    drawAt -= q.Rotate(DVec3.UnitX) * ((1.0 - wheel.Extension) * wheel.Reach);
                // Personnage lointain (plus de 60 m) : maillage au repos, statique sur le GPU (et simplifié
                // par la grille quand il ne fait plus que quelques pixels) ; ni pose ni os à calculer.
                if (suit is not null && drawAt.Length() > FarFigure)
                    AddStatic(scene, suit.Mesh, drawAt, q, castsShadow: drawAt.Length() < 200.0);
                // Scaphandre articulé : maillage déformé par la pose de marche.
                else if (suit is not null)
                {
                    var pose = Environment.GetEnvironmentVariable("APOAPSIS_SUIT_POSE") == "0"
                        ? []
                        : SuitAnimation.Rotations(vessel, suit);
                    AddSkinned(scene, suit, drawAt, q, suit.Pose(pose));
                }
                // MMU dans le dos (Z de la pièce = devant) : deux tours d'azote, le dossier, les bras de commande.
                if (suit is not null && vessel.Mmu)
                {
                    DVec3 At(double x, double y, double z) => drawAt + q.Rotate(new DVec3(x, y, z));
                    var white = MeshVertex.Rgba(0.92f, 0.92f, 0.9f, 1f);
                    var grey = MeshVertex.Rgba(0.3f, 0.3f, 0.32f, 1f);
                    foreach (var x in new[] { -0.3, 0.3 })
                    {
                        AddTube(scene, At(x, -0.35, -0.38), At(x, 0.45, -0.38), 0.12, white);
                        AddTube(scene, At(x, -0.05, -0.3), At(x * 1.3, -0.12, 0.25), 0.035, grey);
                    }
                    AddTube(scene, At(-0.3, 0.05, -0.45), At(0.3, 0.05, -0.45), 0.18, white);
                }
                // Articulations du modèle importé (tuyère orientable, antenne dépliable).
                else if (visual == imported && Models.ModelJoints.Split(part) is { } jointed)
                {
                    TrackFrom = vesselAbs + vessel.Attitude.Rotate(part.Position - com);
                    var rotations = JointRotations(vessel, part, jointed.Pieces);
                    // Hôte de gouvernes découpées : sa base articulée a déjà perdu les gouvernes.
                    var jointedBase = (split is { } hs && part == host ? hs.Base : null) ?? jointed.Base;
                    // CM : vitres en verre.
                    if (part.Id == CmWindows.PartId)
                        jointedBase = CmWindows.Of(jointedBase);
                    AddModel(scene, jointedBase, drawAt, q, Glow(part), part.Rotation);
                    // Pièces portées par une autre (tête d'antenne sur son bras) : pivot et
                    // rotation composés avec ceux du porteur (qui précède dans la liste).
                    var origins = new DVec3[jointed.Pieces.Length];
                    var turns = new DQuat[jointed.Pieces.Length];
                    for (var j = 0; j < jointed.Pieces.Length; j++)
                    {
                        var piece = jointed.Pieces[j];
                        var parent = piece.Joint.Parent;
                        (origins[j], turns[j]) = parent >= 0 && parent < j
                            ? (origins[parent] + turns[parent].Rotate(piece.Pivot - jointed.Pieces[parent].Pivot), turns[parent] * rotations[j])
                            : (piece.Pivot, rotations[j]);
                        origins[j] += JointOffset(part, j); // coulisse (sonde d'amarrage)
                        AddModel(scene, piece.Model, drawAt + q.Rotate(origins[j]), q * turns[j], Glow(part), part.Rotation);
                    }
                }
                else
                {
                    var drawn = (split is { } s && part == host ? s.Base : null) ?? visual;
                    // LM : hublots en verre.
                    if (part.Id == LmWindows.PartId)
                        drawn = LmWindows.Of(drawn);
                    // LM : jambes repliées dans le SLA, déployées après l'extraction (modèle découpé).
                    if (part.Id == LmLegs.PartId && LmLegs.Fold(vessel, part) is var fold and > 0.001)
                    {
                        var legs = LmLegs.Of(drawn);
                        AddModel(scene, legs.Body, drawAt, q, Glow(part), part.Rotation);
                        foreach (var (legModel, hinge, axis) in legs.Legs)
                        {
                            var turn = LmLegs.Turn(axis, fold);
                            AddModel(scene, legModel, drawAt + q.Rotate(hinge - turn.Rotate(hinge)), q * turn, Glow(part), part.Rotation);
                        }
                        drawn = null;
                    }
                    // Wagon de marchandises : son chargement, selon le remplissage (huit niveaux).
                    if (Game.IsCar(part) && part.CrewCapacity == 0 && part.Module<StorageModule>() is { Capacity: > 0.0 } hold && hold.Total > 1.0)
                        AddModel(scene, PartModel.Cargo(part, Math.Clamp((int)Math.Ceiling(hold.Total / hold.Capacity * 8.0), 1, 8)), drawAt, q);
                    // Pièce d'un vaisseau posé, froide, sans peau d'orbiteur : chargée une fois sur le GPU.
                    if (drawn is null)
                    {
                    }
                    else if (vessel.Landed && !thrusting.Contains(part) && Glow(part) <= 0.0 && StaticOk(drawn))
                        AddStatic(scene, drawn, drawAt, q);
                    else
                        AddModel(scene, drawn, drawAt, q, Glow(part), part.Rotation);
                }
                // Voiture de voyageurs à quai : portes ouvertes.
                if (part.CrewCapacity > 0 && Game.IsCar(part) && DoorsOpen?.Invoke(vessel) == true)
                    AddModel(scene, PartModel.OpenDoors(part), drawAt, q);
                // Pièces mobiles des modules (tarière, four, ventilateurs, bras), selon leur activité.
                if (visual == model && model.Movings.Count > 0)
                {
                    var (phase, level) = PartAnimation.Advance(vessel, part);
                    foreach (var moving in model.Movings)
                    {
                        var (offset, turn) = PartAnimation.Pose(moving, phase, level);
                        AddModel(scene, moving.Model, drawAt + q.Rotate(moving.Pivot + offset), q * turn, Glow(part), part.Rotation);
                    }
                }
                if (control is not null && model.ControlSurface is not null)
                    AddProceduralControl(scene, model, center, q, control.Deflection, Glow(part), part.Rotation);
            }

            // Équipage assis au poste (pas le pilote dont on occupe la tête en vue intérieure).
            // Cabine modélisée (poste Apollo, navette) : ses sièges ne sont pas ceux du
            // calcul générique, les figures flotteraient hors de la coque. APOAPSIS_EQUIPAGE=1
            // les remet pour comparaison.
            if (part.Crew > 0 && part.Module<CockpitModule>() is { } seats && part.Id != "astronaute"
                && (Environment.GetEnvironmentVariable("APOAPSIS_EQUIPAGE") == "1" || !CockpitInterior.HasModeledDeck(seats)))
            {
                var (eyes, frame) = CrewFigure.Seats(seats);
                var figure = CrewFigure.Seated();
                var pilot = CrewFigure.PilotSeat(seats);
                for (var i = 0; i < Math.Min(part.Crew, eyes.Count); i++)
                {
                    if (i == pilot && vessel == HidePilotOf)
                        continue;
                    var (hips, rot) = CrewFigure.Place(eyes[i], frame);
                    var at = origin + vessel.Attitude.Rotate(part.Position + part.Rotation.Rotate(hips) - com);
                    AddModel(scene, figure, at, vessel.Attitude * part.Rotation * rot);
                }
            }

            // LM : derrière chaque hublot, un astronaute debout (casque à 45 cm de la vitre) et un fond sombre ; un plafonnier
            // à faisceau court éclaire l'intérieur, à l'ombre de la coque. Vu de l'extérieur seulement.
            if (part.Id == LmWindows.PartId && vessel != HidePilotOf && !part.Hidden
                && Models.ModelLibrary.ForPart(part) is { } lmImported)
            {
                var qp = vessel.Attitude * part.Rotation;
                var partAt = origin + vessel.Attitude.Rotate(part.Position - com);
                var standing = part.Crew > 0 && Characters.Suit is { } lmSuit ? Characters.Baked(lmSuit, Characters.Stance.Standing, 0.02) : null;
                var panes = LmWindows.Panes(lmImported);
                for (var i = 0; i < panes.Count; i++)
                {
                    var (paneCenter, normal) = panes[i];
                    var face = new DVec3(normal.X, 0.0, normal.Z).Normalized();
                    var paneFrame = DQuat.FromBasis(DVec3.UnitY.Cross(face), DVec3.UnitY, face);
                    AddModel(scene, LmWindows.Backing, partAt + qp.Rotate(paneCenter - face * 0.9), qp * paneFrame);
                    if (standing is not null && i < part.Crew)
                    {
                        var feet = paneCenter - face * 0.45 - DVec3.UnitY * 2.05;
                        AddModel(scene, standing, partAt + qp.Rotate(feet), qp * paneFrame);
                    }
                    if (partAt.Length() < 300.0)
                    {
                        var lamp = (partAt + qp.Rotate(paneCenter + paneFrame.Rotate(LmWindows.LampOffset))) * 1e-3;
                        var down = qp.Rotate(-DVec3.UnitY) * 1.5e-3;
                        scene.AddLight(new System.Numerics.Vector3((float)lamp.X, (float)lamp.Y, (float)lamp.Z), 1.2f,
                            new System.Numerics.Vector4((float)down.X, (float)down.Y, (float)down.Z, -0.3f));
                    }
                }
            }

            // CM : derrière chaque vitre un fond sombre ; derrière les trois premières, un astronaute allongé sur sa
            // couchette, tête vers la vitre et regard vers la pointe (on voit son casque). Vu de l'extérieur seulement.
            if (part.Id == CmWindows.PartId && vessel != HidePilotOf && !part.Hidden && !part.Shielded
                && Models.ModelJoints.Split(part) is { } cmJointed)
            {
                var qp = vessel.Attitude * part.Rotation;
                var partAt = origin + vessel.Attitude.Rotate(part.Position - com);
                var panes = CmWindows.Panes(cmJointed.Base);
                var lying = part.Crew > 0 ? CrewFigure.Seated() : null;
                // Les trois couchettes côte à côte : vitres de rendez-vous et écoutille (les plus proches de l'axe X = 0).
                var couches = panes.Where(p => Math.Abs(p.Center.X) < 0.9).OrderBy(p => p.Center.X).Take(Math.Min(part.Crew, 3)).ToList();
                for (var i = 0; i < panes.Count; i++)
                {
                    var (paneCenter, normal) = panes[i];
                    var side = DVec3.UnitY.Cross(normal);
                    side = side.LengthSquared() > 1e-6 ? side.Normalized() : DVec3.UnitX;
                    var paneFrame = DQuat.FromBasis(side, normal.Cross(side), normal);
                    AddModel(scene, CmWindows.Backing, partAt + qp.Rotate(paneCenter - normal * 0.6), qp * paneFrame);
                    if (lying is not null && couches.Contains(panes[i]))
                    {
                        // Tête 45 cm derrière la vitre, vers le côté de la vitre ; visage tourné vers la pointe (+Y).
                        var head = paneCenter - normal * 0.45;
                        var toward = new DVec3(normal.X, 0.0, normal.Z);
                        toward = toward.LengthSquared() > 1e-6 ? toward.Normalized() : -DVec3.UnitZ;
                        var rotation = DQuat.FromBasis(toward.Cross(DVec3.UnitY), toward, DVec3.UnitY);
                        AddModel(scene, lying, partAt + qp.Rotate(head - toward * 0.76), qp * rotation);
                    }
                    // Éclairage de cabine : faisceau court juste derrière la vitre, vers l'intérieur.
                    if (partAt.Length() < 300.0 && couches.Contains(panes[i]))
                    {
                        var lamp = (partAt + qp.Rotate(paneCenter - normal * 0.15)) * 1e-3;
                        var into = qp.Rotate(-normal) * 1.2e-3;
                        scene.AddLight(new System.Numerics.Vector3((float)lamp.X, (float)lamp.Y, (float)lamp.Z), 1.0f,
                            new System.Numerics.Vector4((float)into.X, (float)into.Y, (float)into.Z, -0.3f));
                    }
                }
            }

            // Train : jambe le long de +X de la pièce, roue au bout (essieu selon Z) ; roue de
            // flanc : essieu qui sort sur le côté, jambe vers le bas (Vessel.WheelFrame).
            if (!part.Hidden && imported is null && wheel is { Extension: > 0.02 })
                AddWheel(scene, wheel, part.Position, part.Rotation, part.SizeX, origin - vessel.Attitude.Rotate(com), vessel.Attitude);

            // Aile d'avion : volets de bord de fuite et becs de bord d'attaque, braqués vers le bas selon leur sortie.
            if (vessel.Flaps > 0.02 && !part.Hidden && part.Module<AeroSurfaceModule>() is { IsControl: false } wing)
                AddFlaps(scene, vessel, part, wing, center);

            // Parachute ouvert : dôme dans le sens du vent relatif, suspentes jusqu'à la pièce.
            if (part.Module<ParachuteModule>() is { IsOpen: true } chute)
                AddCanopy(scene, center, vessel.RelativeWind, chute.CurrentArea);

            // Flamme : cône orange sous chaque tuyère, longueur selon la poussée.
            if (thrusting.Contains(part) && part.Module<EngineModule>() is { } engine)
            {
                var power = engine.Solid ? 1.0 : vessel.Throttle;
                // Panne sèche : plus de flamme dès que la poussée réelle tombe à zéro.
                if (power <= 0.01 || engine.Flameout || engine.CurrentThrust <= 0.0)
                    continue;
                // Dans le vide, le jet n'est plus contenu par l'air : il s'évase énormément et s'allonge.
                var vacuum = Math.Clamp(1.0 - vessel.PressureAtm, 0.0, 1.0);
                var look = Plume(engine, vessel, power);
                var nozzles = part.Nozzles.Count > 0
                    ? part.Nozzles.Select(n => new PartModel.Nozzle(n.Exit, n.Radius)).ToList()
                    : model.Nozzles.Count > 0
                        ? model.Nozzles
                        : [new PartModel.Nozzle(new DVec3(0.0, -part.Height * 0.5, 0.0), part.Radius * 0.8)];
                // Tuyère orientable : la flamme suit le cardan du modèle.
                var gimbal = imported is not null ? GimbalOf(part) : null;
                if (engine.AirBreathing && vessel.ThrustReversed)
                {
                    // Inverseurs : deux jets courts vers l'avant et sur les côtés, de part et d'autre de la nacelle.
                    var r = part.Radius;
                    foreach (var s in new[] { -1.0, 1.0 })
                    {
                        var dir = q.Rotate(new DVec3(s, 1.0, 0.0).Normalized());
                        var at = center + q.Rotate(new DVec3(s * r, -part.Height * 0.15, 0.0));
                        AddFrustum(scene, at + dir * (r * 0.9), DQuat.FromTo(DVec3.UnitY, -dir), r * 0.5, r * 0.15, r * 1.8,
                            MeshVertex.Rgba(0.75f, 0.72f, 0.7f, 0f));
                    }
                    continue;
                }
                foreach (var nozzle in nozzles)
                {
                    var scale = Math.Max(nozzle.Radius, 0.1);
                    var (exitLocal, qn) = gimbal is { } gb
                        ? (gb.Pivot + gb.Rotation.Rotate(nozzle.Exit - gb.Pivot), q * gb.Rotation)
                        : (nozzle.Exit, q);
                    var length = scale * (3.0 + 6.0 * power) * look.Length * (1.0 + 1.2 * vacuum);
                    var spread = scale * look.Width * (1.0 + 3.0 * vacuum * vacuum);
                    var exit = center + q.Rotate(exitLocal);
                    var down = qn.Rotate(DVec3.UnitY);
                    if (look.Sheath)
                        AddFrustum(scene, exit - down * (length * 0.5), qn, spread * 0.2, scale * 0.95, length, look.Outer);

                    // Cœur, court, au ras de la tuyère.
                    var core = length * look.Core;
                    AddFrustum(scene, exit - down * (core * 0.5), qn, 0.02, scale * 0.55, core, look.Inner);

                    // Losanges de choc : disques brillants sur l'axe, serrés près du sol, effacés en altitude.
                    var shocks = look.Diamonds ? (int)Math.Round(5.0 * Math.Clamp((vessel.PressureAtm - 0.15) / 0.5, 0.0, 1.0)) : 0;
                    for (var k = 0; k < shocks; k++)
                    {
                        var d = scale * (1.3 + 1.7 * k);
                        if (d > length * 0.9)
                            break;
                        // Un peu plus large que la flamme à cet endroit (elle est opaque) : anneau brillant visible.
                        var cone = scale * 0.95 + (spread * 0.2 - scale * 0.95) * (d / length);
                        var size = (look.Sheath ? cone * 1.08 : scale * (0.5 - 0.06 * k));
                        AddFrustum(scene, exit - down * d, qn, size, size, scale * 0.3, look.Diamond);
                    }
                }
            }

            // Réacteur : soufflante qui tourne avec le régime, à l'entrée d'air (+Y de la pièce).
            if (part.Module<EngineModule>() is { AirBreathing: true } fan && !part.Hidden)
                AddFan(scene, vessel, part, fan, center, q);

            // RCS : jets de monergol aux quatre sorties, du côté qui pousse.
            var firing = part.Module<RcsModule>() is { } rcs ? DebugRcs ?? rcs.Firing : 0.0;
            if (firing > 0.02)
            {
                var k = Math.Clamp(firing, 0.0, 1.0);
                var puff = MeshVertex.Rgba(0.90f, 0.94f, 1f, 0f);
                var reach = 0.28 + 0.75 * k;
                var tr = vessel.Translate.LengthSquared() > 0.04 ? vessel.Translate.Normalized() : DVec3.Zero;
                var ctl = vessel.Control.LengthSquared() > 1e-9 ? vessel.Control.Normalized() : DVec3.Zero;
                var lever = part.Position - com;
                var dirs = new[] { DVec3.UnitX, -DVec3.UnitX, DVec3.UnitY, -DVec3.UnitY };
                var lit = 0;
                foreach (var dir in dirs)
                {
                    if (DebugRcs is null)
                    {
                        // Le jet part vers dir : la poussée va donc vers -dir.
                        var push = -dir;
                        var score = tr.Dot(push);
                        var torque = lever.Cross(push);
                        if (ctl.LengthSquared() > 1e-9 && torque.LengthSquared() > 1e-12)
                            score = Math.Max(score, torque.Normalized().Dot(ctl));
                        if (score <= 0.25)
                            continue;
                    }
                    var extent = dir.X != 0.0 ? part.SizeX * 0.35 : part.SizeY * 0.35;
                    var startAt = center + q.Rotate(dir * extent);
                    var jet = q * DQuat.FromTo(DVec3.UnitY, dir);
                    AddFrustum(scene, startAt + q.Rotate(dir) * (reach * 0.5), jet, 0.02, 0.05 + 0.12 * k, reach, puff);
                    lit++;
                }
                // Aucune sortie retenue (demande hors des axes du bloc) : les quatre crachent.
                if (lit == 0)
                    foreach (var dir in dirs)
                    {
                        var extent = dir.X != 0.0 ? part.SizeX * 0.35 : part.SizeY * 0.35;
                        var startAt = center + q.Rotate(dir * extent);
                        var jet = q * DQuat.FromTo(DVec3.UnitY, dir);
                        AddFrustum(scene, startAt + q.Rotate(dir) * (reach * 0.5), jet, 0.02, 0.05 + 0.12 * k, reach, puff);
                    }
            }
        }
    }

    /// <summary>État animé des articulations d'une pièce : cardan lissé, dépliage (0..1) par articulation.</summary>
    private sealed class JointState
    {
        public double Pitch, Yaw;
        public double[] Deploy = [];
        public (double Yaw, double Pitch)[] Aim = [];
        public long Ticks;
        public DQuat[] Rotations = [];
        public DVec3[] Offsets = [];
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Part, JointState> Joints = new();

    /// <summary>Glissement de la pièce mobile <paramref name="index"/> (articulation « slide »), calculé par <see cref="JointRotations"/>.</summary>
    private static DVec3 JointOffset(Part part, int index) =>
        Joints.TryGetValue(part, out var st) && index < st.Offsets.Length ? st.Offsets[index] : DVec3.Zero;

    /// <summary>APOAPSIS_DEPLOIEMENT=0..1 et APOAPSIS_CARDAN=degrés : articulations forcées (captures de mise au point).</summary>
    private static readonly double? DebugDeploy = DebugNumber("APOAPSIS_DEPLOIEMENT");
    private static readonly double? DebugGimbal = DebugNumber("APOAPSIS_CARDAN") * (Math.PI / 180.0);

    private static double? DebugNumber(string name) =>
        double.TryParse(Environment.GetEnvironmentVariable(name), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : null;

    /// <summary>
    /// Rotation de chaque pièce mobile (repère de la pièce, autour de son pivot), mise à jour
    /// au fil du temps réel : la tuyère suit la commande de cardan du moteur (celle qui donne
    /// le couple dans Vessel : tangage autour de X, lacet autour de Z du vaisseau), l'antenne
    /// se déplie quand plus rien n'est accroché sous la pièce. Au premier dessin, les
    /// articulations prennent directement leur position (pas d'animation au chargement).
    /// </summary>
    private static DQuat[] JointRotations(Vessel vessel, Part part, Models.JointPiece[] pieces)
    {
        var st = Joints.GetValue(part, _ => new JointState());
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        var first = st.Ticks == 0;
        var dt = first ? 0.0 : Math.Clamp((now - st.Ticks) / (double)System.Diagnostics.Stopwatch.Frequency, 0.0, 0.1);
        st.Ticks = now;
        if (st.Deploy.Length != pieces.Length)
            (st.Deploy, st.Rotations, st.Aim, st.Offsets) = (new double[pieces.Length], new DQuat[pieces.Length], new (double, double)[pieces.Length], new DVec3[pieces.Length]);
        for (var i = 0; i < pieces.Length; i++)
        {
            var piece = pieces[i];
            var joint = piece.Joint;
            if (joint.Kind == "gimbal" && part.Module<EngineModule>() is { } engine)
            {
                var g = engine.Active && engine.CurrentThrust > 0.0 ? engine.Gimbal * engine.GimbalLimit : 0.0;
                // Couple +X : poussée inclinée vers −Z, donc sortie de tuyère vers +Z (rotation
                // négative autour de X) ; couple +Z : sortie vers −X (rotation négative autour de Z).
                var (pitch, yaw) = DebugGimbal is { } dg ? (dg, dg) : (-vessel.Control.X * g, -vessel.Control.Z * g);
                var k = first || DebugGimbal is not null ? 1.0 : 1.0 - Math.Exp(-dt * 12.0);
                st.Pitch += (pitch - st.Pitch) * k;
                st.Yaw += (yaw - st.Yaw) * k;
                var inVessel = DQuat.FromAxisAngle(DVec3.UnitX, st.Pitch) * DQuat.FromAxisAngle(DVec3.UnitZ, st.Yaw);
                st.Rotations[i] = part.Rotation.Conjugate() * inVessel * part.Rotation;
            }
            else if (joint.Kind == "slide")
            {
                // Coulisse menée par un état du vaisseau (sonde d'amarrage) : la pièce glisse de Axis (repère de la pièce).
                var target = joint.Signal == "probe" ? Math.Clamp(vessel.ProbeRetracted, 0.0, 1.0) : 0.0;
                var step = dt / Math.Max(joint.Seconds, 0.1);
                st.Deploy[i] = first ? target : st.Deploy[i] + Math.Clamp(target - st.Deploy[i], -step, step);
                var t = st.Deploy[i] * st.Deploy[i] * (3.0 - 2.0 * st.Deploy[i]);
                st.Rotations[i] = DQuat.Identity;
                st.Offsets[i] = joint.Axis * t;
            }
            else if (joint.Kind == "deploy" && joint.Axis.LengthSquared() > 1e-12)
            {
                var target = DebugDeploy ?? (Covered(vessel, part) ? 0.0 : 1.0);
                var step = dt / Math.Max(joint.Seconds, 0.1);
                st.Deploy[i] = first || DebugDeploy is not null ? target : st.Deploy[i] + Math.Clamp(target - st.Deploy[i], -step, step);
                var t = st.Deploy[i];
                var eased = t * t * (3.0 - 2.0 * t);
                st.Rotations[i] = DQuat.FromAxisAngle(joint.Axis.Normalized(), (1.0 - eased) * piece.StowAngle);
            }
            else if (joint.Kind == "hinge" && joint.Axis.LengthSquared() > 1e-12)
            {
                // Charnière menée par un état du vaisseau : trappes et jambes de train, portes
                // de soute (plage du signal → 0..1, adouci), volet de corps (−1..1, direct).
                double t;
                if (joint.Signal == "body_flap")
                    t = BodyFlap(vessel);
                else if (joint.Signal == "fired")
                {
                    // Panneaux du SLA : s'ouvrent (en Seconds) une fois le découpleur de la pièce déclenché.
                    var target = DebugDeploy ?? (part.Module<DecouplerModule>() is { Fired: true } ? 1.0 : 0.0);
                    var step = dt / Math.Max(joint.Seconds, 0.1);
                    st.Deploy[i] = first || DebugDeploy is not null ? target : st.Deploy[i] + Math.Clamp(target - st.Deploy[i], -step, step);
                    t = st.Deploy[i] * st.Deploy[i] * (3.0 - 2.0 * st.Deploy[i]);
                }
                else
                {
                    var s = joint.Signal switch
                    {
                        "gear" => DebugGear ?? vessel.GearExtension,
                        "bay" => DebugBay ?? vessel.BayDoors,
                        "speedbrake" => DebugSpeedBrake ?? vessel.SpeedBrake,
                        _ => 0.0,
                    };
                    var span = joint.RangeHi - joint.RangeLo;
                    t = Math.Clamp(span > 1e-9 ? (s - joint.RangeLo) / span : s >= joint.RangeHi ? 1.0 : 0.0, 0.0, 1.0);
                    t = t * t * (3.0 - 2.0 * t);
                }
                st.Rotations[i] = DQuat.FromAxisAngle(joint.Axis.Normalized(), joint.Angle * (joint.Reverse ? 1.0 - t : t));
            }
            else if (joint.Kind == "aim")
            {
                // Pointage vers la Terre, seulement une fois le bras porteur déplié.
                var parentOpen = joint.Parent is >= 0 and var pi && pi < i ? st.Deploy[pi] : 1.0;
                var target = (0.0, 0.0);
                if (parentOpen >= 1.0 && TrackTarget is { } track)
                {
                    var toTarget = vessel.Attitude.RotateInverse(track - TrackFrom);
                    var local = part.Rotation.RotateInverse(toTarget);
                    if (local.LengthSquared() > 1.0)
                        target = AimAngles(joint, local.Normalized());
                }
                if (DebugAim is { } da)
                    target = (da, da * 0.5);
                // Butées du cardan : hors de portée, l'antenne s'arrête en butée.
                target = (Math.Clamp(Wrap(target.Item1), joint.YawMin, joint.YawMax),
                    Math.Clamp(target.Item2, joint.PitchMin, joint.PitchMax));
                var step = Math.PI * dt / Math.Max(joint.Seconds, 0.1);
                var (yaw, pitch) = st.Aim[i];
                st.Aim[i] = first ? target : (yaw + Math.Clamp(target.Item1 - yaw, -step, step),
                    pitch + Math.Clamp(target.Item2 - pitch, -step, step));
                (yaw, pitch) = st.Aim[i];
                var yawQ = DQuat.FromAxisAngle(joint.Axis.Normalized(), yaw);
                st.Rotations[i] = DQuat.FromAxisAngle(yawQ.Rotate(joint.Axis2.Normalized()), pitch) * yawQ;
            }
            else
                st.Rotations[i] = DQuat.Identity;
        }
        return st.Rotations;
    }

    /// <summary>APOAPSIS_TRAIN, APOAPSIS_SOUTE, APOAPSIS_AEROFREIN = 0..1 : mécanismes forcés (captures).</summary>
    private static readonly double? DebugGear = DebugNumber("APOAPSIS_TRAIN");
    private static readonly double? DebugBay = DebugNumber("APOAPSIS_SOUTE");
    private static readonly double? DebugSpeedBrake = DebugNumber("APOAPSIS_AEROFREIN");

    /// <summary>
    /// Volet de corps (−1..1) : suit la part de tangage des élevons (moyenne de leurs braquages
    /// ramenés au repère du vaisseau ; le roulis, opposé d'un côté à l'autre, s'annule).
    /// </summary>
    private static double BodyFlap(Vessel vessel)
    {
        var (sum, n) = (0.0, 0);
        foreach (var p in vessel.Parts)
            if (p.ModelCut is not null && !p.SpeedBrake && p.Module<AeroSurfaceModule>() is { IsControl: true } a
                && p.Rotation.Rotate(DVec3.UnitX) is var x && Math.Abs(x.X) > 0.9)
                (sum, n) = (sum + a.Deflection / a.MaxDeflection * Math.Sign(x.X), n + 1);
        return n > 0 ? Math.Clamp(sum / n, -1.0, 1.0) : 0.0;
    }

    /// <summary>Cible des antennes orientables (position absolue, la Terre) et position du vaisseau dessiné.</summary>
    public static DVec3? TrackTarget;
    private static DVec3 TrackFrom;

    /// <summary>APOAPSIS_VISEE=degrés : lacet forcé de l'antenne (tangage à moitié), captures.</summary>
    private static readonly double? DebugAim = DebugNumber("APOAPSIS_VISEE") * (Math.PI / 180.0);

    private static double Wrap(double a) => Math.IEEERemainder(a, 2.0 * Math.PI);

    /// <summary>
    /// Angles de lacet (autour de Axis) puis de tangage (autour de Axis2 tourné par le lacet)
    /// qui amènent Boresight sur <paramref name="d"/> (repère de la pose de référence).
    /// </summary>
    public static (double Yaw, double Pitch) AimAngles(ModelJoint joint, DVec3 d)
    {
        var a1 = joint.Axis.Normalized();
        var b = joint.Boresight.Normalized();
        var bp = b - a1 * b.Dot(a1);
        var dp = d - a1 * d.Dot(a1);
        if (bp.LengthSquared() < 1e-9 || dp.LengthSquared() < 1e-9)
            return (0.0, 0.0);
        var yaw = Math.Atan2(a1.Dot(bp.Cross(dp)), bp.Dot(dp));
        var a2 = DQuat.FromAxisAngle(a1, yaw).Rotate(joint.Axis2.Normalized());
        var b1 = DQuat.FromAxisAngle(a1, yaw).Rotate(b);
        var pitch = Math.Atan2(a2.Dot(b1.Cross(d)), b1.Dot(d));
        return (yaw, pitch);
    }

    /// <summary>Une autre pièce est accrochée sous celle-ci (dans l'axe, sous sa base) : adaptateur, étage.</summary>
    private static bool Covered(Vessel vessel, Part part)
    {
        var down = part.Rotation.Rotate(-DVec3.UnitY);
        var bottom = part.Position + down * (part.Height * 0.5);
        foreach (var other in vessel.Parts)
        {
            if (other == part)
                continue;
            var d = other.Position - bottom;
            var along = d.Dot(down);
            if (along > -0.05 && (d - down * along).Length() < part.MaxRadius * 1.2)
                return true;
        }
        return false;
    }

    /// <summary>Cardan courant du modèle de la pièce (pivot et rotation, repère de la pièce), s'il en a un.</summary>
    private static (DVec3 Pivot, DQuat Rotation)? GimbalOf(Part part)
    {
        if (Models.ModelJoints.Split(part) is not { } jointed || !Joints.TryGetValue(part, out var st)
            || st.Rotations.Length != jointed.Pieces.Length)
            return null;
        for (var i = 0; i < jointed.Pieces.Length; i++)
            if (jointed.Pieces[i].Joint.Kind == "gimbal")
                return (jointed.Pieces[i].Pivot, st.Rotations[i]);
        return null;
    }

    /// <summary>
    /// Échauffement de la pièce (0..1) : au-delà de 700 K elle rougeoie, émissive au-delà
    /// de 40 % du chemin vers sa température limite — la rentrée se voit.
    /// </summary>
    private static double Glow(Part part) =>
        Math.Clamp((part.Temperature - 700.0) / Math.Max(part.MaxTemp - 700.0, 100.0), 0.0, 1.0);

    private static uint Heat(uint color, double glow)
    {
        if (glow <= 0.0)
            return color;
        var r = (color & 0xFF) / 255f;
        var g = ((color >> 8) & 0xFF) / 255f;
        var b = ((color >> 16) & 0xFF) / 255f;
        var a = (color >> 24) / 255f;
        var hot = (R: 1f, G: 0.35f + 0.45f * (float)glow, B: 0.1f + 0.3f * (float)glow);
        var t = (float)Math.Min(glow * 1.5, 1.0);
        return MeshVertex.Rgba(r + (hot.R - r) * t, g + (hot.G - g) * t, b + (hot.B - b) * t, glow > 0.4 ? 0f : a);
    }

    /// <summary>Recopie le modèle détaillé d'une pièce (repère de la pièce → km relatifs à la caméra).</summary>
    /// <summary>
    /// <paramref name="partFrame"/> : rotation de la pièce dans son vaisseau, pour décider
    /// quelles faces regardent le ventre (−Z du vaisseau : tuiles noires d'orbiteur).
    /// </summary>
    /// <summary>Vitrages repoussés à la passe transparente (après tous les opaques).</summary>
    private static readonly List<(PartModel Model, DVec3 Center, DQuat Q, DQuat? Frame)> DeferredGlass = [];

    /// <summary>Dessine les vitrages repoussés : début de la passe transparente.</summary>
    public static void FlushGlass(SceneView scene)
    {
        if (DeferredGlass.Count == 0)
            return;
        if (scene.MeshBlendStart < 0)
            scene.MeshBlendStart = scene.MeshIndexCount;
        foreach (var (model, center, q, frame) in DeferredGlass)
            AddModel(scene, model, center, q, 0.0, frame);
        DeferredGlass.Clear();
    }

    private static bool _overflowWarned;

    /// <summary>APOAPSIS_RCS=0..1 : jets RCS forcés (captures de mise au point).</summary>
    private static readonly double? DebugRcs = DebugNumber("APOAPSIS_RCS");

    /// <summary>APOAPSIS_BRAQUAGE=degrés : gouvernes découpées braquées (captures de mise au point).</summary>
    private static readonly double DebugDeflection =
        double.TryParse(Environment.GetEnvironmentVariable("APOAPSIS_BRAQUAGE"), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var deg) ? deg * Math.PI / 180.0 : 0.0;

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PartModel, StaticMesh> Statics = new();

    /// <summary>
    /// Modèle immobile et lourd (bâtiment du centre spatial) : chargé une fois sur le GPU, puis
    /// seulement placé à chaque frame (pas de recopie des sommets) ; ses vitrages restent dynamiques.
    /// </summary>
    public static void AddStatic(SceneView scene, PartModel model, DVec3 center, DQuat q, bool castsShadow = true)
    {
        if (scene.StaticDraws.Count + scene.BoneSlotsUsed >= SceneView.MaxStatics - 1)
        {
            AddModel(scene, model, center, q); // plus de place : recopié comme un modèle ordinaire
            return;
        }
        if (model.Glass is { } glassModel && scene.MeshBlendStart < 0)
            DeferredGlass.Add((glassModel, center, q, null));
        var mesh = Statics.GetValue(model, BuildStatic);
        static System.Numerics.Vector3 F(DVec3 v) => new((float)v.X, (float)v.Y, (float)v.Z);
        var bounds = center + q.Rotate(new DVec3(mesh.BoundsCenter.X, mesh.BoundsCenter.Y, mesh.BoundsCenter.Z));
        // Taille à l'écran (pixels) : modèle simplifié au loin, rien sous 1,5 pixel.
        var distance = bounds.Length();
        var pixels = distance > mesh.BoundsRadius && scene.PixelAngle > 0f ? mesh.BoundsRadius / distance / scene.PixelAngle : double.PositiveInfinity;
        var drawn = Lod(mesh, pixels);
        scene.StaticDraws.Add((drawn, F(center * 1e-3), F(q.Rotate(DVec3.UnitX)), F(q.Rotate(DVec3.UnitY)), F(q.Rotate(DVec3.UnitZ)), castsShadow,
            pixels >= 1.5 && InView(scene, bounds, mesh.BoundsRadius)));
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PartModel, object> StaticVerdicts = new();

    /// <summary>Le modèle peut-il être statique ? Pas s'il a la peau d'orbiteur (ventre ombré selon l'assiette).</summary>
    private static bool StaticOk(PartModel model) =>
        (bool)StaticVerdicts.GetValue(model, m => !m.Frozen().Materials.Contains(PartModel.Mat.Orbiter));

    /// <summary>Versions simplifiées, calculées en tâche de fond (pas d'à-coup) : maillage et niveau.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(StaticMesh Mesh, int Level), Task<StaticMesh>> Lods = new();

    /// <summary>
    /// Niveau de détail d'un gros maillage statique selon sa taille à l'écran : complet au-delà de
    /// 300 pixels, simplifié (grille de 1/60 du rayon) jusqu'à 80, très simplifié (1/18) en deçà ;
    /// le complet tant que la version simplifiée n'est pas prête.
    /// </summary>
    private static StaticMesh Lod(StaticMesh mesh, double pixels)
    {
        if (pixels >= 300.0 || mesh.Vertices.Length < 4000)
            return mesh;
        var level = pixels >= 80.0 ? 1 : 2;
        var task = Lods.GetOrAdd((mesh, level), k => Task.Run(() => Decimate(k.Mesh, k.Mesh.BoundsRadius / (k.Level == 1 ? 60f : 18f))));
        return task.IsCompletedSuccessfully ? task.Result : mesh;
    }

    /// <summary>
    /// Simplification par regroupement : les sommets d'une même case de la grille fusionnent en un
    /// (le premier rencontré) ; les triangles devenus plats disparaissent.
    /// </summary>
    private static StaticMesh Decimate(StaticMesh mesh, float cell)
    {
        cell = Math.Max(cell, 0.05f);
        var map = new int[mesh.Vertices.Length];
        var cells = new Dictionary<(int, int, int, uint), int>();
        var kept = new List<MeshVertex>();
        for (var i = 0; i < mesh.Vertices.Length; i++)
        {
            var v = mesh.Vertices[i];
            // Une case par matériau et par couleur : les arêtes entre teintes restent nettes.
            var key = ((int)MathF.Floor(v.X / cell), (int)MathF.Floor(v.Y / cell), (int)MathF.Floor(v.Z / cell), v.Color ^ (v.Material << 24));
            if (!cells.TryGetValue(key, out var index))
            {
                cells[key] = index = kept.Count;
                kept.Add(v);
            }
            map[i] = index;
        }
        var indices = new List<uint>(mesh.Indices.Length / 2);
        for (var t = 0; t + 2 < mesh.Indices.Length; t += 3)
        {
            var (a, b, c) = (map[mesh.Indices[t]], map[mesh.Indices[t + 1]], map[mesh.Indices[t + 2]]);
            if (a != b && b != c && a != c)
                indices.AddRange([(uint)a, (uint)b, (uint)c]);
        }
        return new StaticMesh { Vertices = [.. kept], Indices = [.. indices], BoundsCenter = mesh.BoundsCenter, BoundsRadius = mesh.BoundsRadius };
    }

    /// <summary>
    /// La sphère (centre en mètres relatif à la caméra, rayon) touche-t-elle le champ de vision ?
    /// Cône englobant la pyramide de vue : test prudent (dans le doute, on dessine).
    /// </summary>
    public static bool InView(SceneView scene, DVec3 center, double radius)
    {
        var d = center.Length();
        if (d <= radius || scene.TanFov <= 0f)
            return true;
        var forward = new DVec3(scene.Fx, scene.Fy, scene.Fz);
        var half = Math.Atan(scene.TanFov * Math.Sqrt(1.0 + scene.Aspect * scene.Aspect));
        var angle = Math.Acos(Math.Clamp(center.Dot(forward) / (d * Math.Max(forward.Length(), 1e-9)), -1.0, 1.0));
        return angle <= half + Math.Asin(Math.Min(radius / d, 1.0)) + 0.02;
    }

    /// <summary>Sphère englobante d'un modèle figé (positions en mètres) : centre de la boîte, rayon maximal.</summary>
    private static (System.Numerics.Vector3 Center, float Radius) Bounds(PartModel.FrozenModel frozen)
    {
        var n = frozen.Positions.Length / 3;
        if (n == 0)
            return (default, 0f);
        float x0 = float.MaxValue, y0 = float.MaxValue, z0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue, z1 = float.MinValue;
        for (var i = 0; i < n; i++)
        {
            float x = frozen.Positions[i * 3], y = frozen.Positions[i * 3 + 1], z = frozen.Positions[i * 3 + 2];
            (x0, y0, z0) = (Math.Min(x0, x), Math.Min(y0, y), Math.Min(z0, z));
            (x1, y1, z1) = (Math.Max(x1, x), Math.Max(y1, y), Math.Max(z1, z));
        }
        var c = new System.Numerics.Vector3((x0 + x1) * 0.5f, (y0 + y1) * 0.5f, (z0 + z1) * 0.5f);
        var r = 0f;
        for (var i = 0; i < n; i++)
            r = Math.Max(r, System.Numerics.Vector3.Distance(c, new(frozen.Positions[i * 3], frozen.Positions[i * 3 + 1], frozen.Positions[i * 3 + 2])));
        return (c, r);
    }

    private static StaticMesh BuildStatic(PartModel model)
    {
        var frozen = model.Frozen();
        var n = frozen.Materials.Length;
        var vertices = new MeshVertex[n];
        for (var i = 0; i < n; i++)
        {
            float x = frozen.Positions[i * 3], y = frozen.Positions[i * 3 + 1], z = frozen.Positions[i * 3 + 2];
            vertices[i] = new MeshVertex
            {
                X = x, Y = y, Z = z,
                Nx = frozen.Normals[i * 3], Ny = frozen.Normals[i * 3 + 1], Nz = frozen.Normals[i * 3 + 2],
                Color = frozen.Colors[i],
                Lx = x, Ly = y, Lz = z,
                Material = frozen.Materials[i],
                U = frozen.Tex[i * 3], V = frozen.Tex[i * 3 + 1], Layer = frozen.Tex[i * 3 + 2],
            };
        }
        var (bc, br) = Bounds(frozen);
        return new StaticMesh { Vertices = vertices, Indices = [.. frozen.Indices.Select(i => (uint)i)], BoundsCenter = bc, BoundsRadius = br };
    }

    public static void AddModel(SceneView scene, PartModel model, DVec3 center, DQuat q, double glow = 0.0, DQuat? partFrame = null)
    {
        if (model.Glass is { } glassModel && scene.MeshBlendStart < 0)
            DeferredGlass.Add((glassModel, center, q, partFrame));
        var count = model.Positions.Count;
        if (scene.MeshVertexCount + count > SceneView.MaxMeshVertices
            || scene.MeshIndexCount + model.Indices.Count > SceneView.MaxMeshIndices)
        {
            if (!_overflowWarned)
            {
                _overflowWarned = true;
                Console.WriteLine($"[apoapsis] scène pleine : modèle de {count} sommets non dessiné ({scene.MeshVertexCount} / {SceneView.MaxMeshVertices})");
            }
            return;
        }

        // Rotation en matrice float une fois par pièce, puis une boucle serrée sur les
        // sommets figés du modèle (les maths double par sommet coûtaient ~10 ms par frame).
        var (ax, ay, az) = (q.Rotate(DVec3.UnitX), q.Rotate(DVec3.UnitY), q.Rotate(DVec3.UnitZ));
        float m00 = (float)ax.X, m10 = (float)ax.Y, m20 = (float)ax.Z;
        float m01 = (float)ay.X, m11 = (float)ay.Y, m21 = (float)ay.Z;
        float m02 = (float)az.X, m12 = (float)az.Y, m22 = (float)az.Z;
        const float km = 1f / 1000f;
        float cx = (float)(center.X * 1e-3), cy = (float)(center.Y * 1e-3), cz = (float)(center.Z * 1e-3);

        var frozen = model.Frozen();
        var pos = frozen.Positions;
        var nrm = frozen.Normals;
        var colors = frozen.Colors;
        var materials = frozen.Materials;
        var tex = frozen.Tex;
        var belly = partFrame ?? DQuat.Identity;
        var bz = belly.Rotate(DVec3.UnitX).Z;
        var by = belly.Rotate(DVec3.UnitY).Z;
        var bw = belly.Rotate(DVec3.UnitZ).Z;
        var vertices = scene.MeshVertices;
        var start = scene.MeshVertexCount;
        void Range(int from, int to)
        {
            for (var i = from; i < to; i++)
            {
                float x = pos[i * 3], y = pos[i * 3 + 1], z = pos[i * 3 + 2];
                float nx = nrm[i * 3], ny = nrm[i * 3 + 1], nz = nrm[i * 3 + 2];
                var material = materials[i];
                if (material == PartModel.Mat.Orbiter && bz * nx + by * ny + bw * nz < -0.15)
                    material |= PartModel.Mat.BellyBit;
                vertices[start + i] = new MeshVertex
                {
                    X = cx + (m00 * x + m01 * y + m02 * z) * km,
                    Y = cy + (m10 * x + m11 * y + m12 * z) * km,
                    Z = cz + (m20 * x + m21 * y + m22 * z) * km,
                    Nx = m00 * nx + m01 * ny + m02 * nz,
                    Ny = m10 * nx + m11 * ny + m12 * nz,
                    Nz = m20 * nx + m21 * ny + m22 * nz,
                    Color = glow > 0.0 ? Heat(colors[i], glow) : colors[i],
                    Lx = x, Ly = y, Lz = z,
                    Material = material,
                    U = tex[i * 3], V = tex[i * 3 + 1], Layer = tex[i * 3 + 2],
                };
            }
        }
        var source = frozen.Indices;
        var indices = scene.MeshIndices;
        var at = scene.MeshIndexCount;
        // Gros modèles (bâtiments du centre spatial, lanceurs importés) : par blocs sur tous les cœurs.
        if (count >= ParallelVertices)
        {
            var blocks = (count + ParallelBlock - 1) / ParallelBlock;
            Parallel.For(0, blocks, b => Range(b * ParallelBlock, Math.Min(count, (b + 1) * ParallelBlock)));
            var indexBlocks = (source.Length + ParallelBlock * 3 - 1) / (ParallelBlock * 3);
            Parallel.For(0, indexBlocks, b =>
            {
                var end = Math.Min(source.Length, (b + 1) * ParallelBlock * 3);
                for (var k = b * ParallelBlock * 3; k < end; k++)
                    indices[at + k] = (uint)(start + source[k]);
            });
        }
        else
        {
            Range(0, count);
            for (var k = 0; k < source.Length; k++)
                indices[at + k] = (uint)(start + source[k]);
        }
        scene.MeshVertexCount += count;
        scene.MeshIndexCount = at + source.Length;
    }

    /// <summary>Taille à partir de laquelle un modèle est recopié sur plusieurs cœurs, et taille des blocs (sommets).</summary>
    private const int ParallelVertices = 24_000, ParallelBlock = 8_192;

    private static bool _suitLogged;

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Models.SkinnedModel, StaticMesh> Skins = new();

    /// <summary>Peau chargée une fois sur le GPU : sommets au repos, quatre os et quatre poids rangés dans « local ».</summary>
    private static StaticMesh BuildSkin(Models.SkinnedModel suit)
    {
        var frozen = suit.Mesh.Frozen();
        var n = frozen.Materials.Length;
        var vertices = new MeshVertex[n];
        for (var i = 0; i < n; i++)
        {
            uint joints = 0, weights = 0;
            for (var k = 0; k < 4; k++)
            {
                var w = suit.Weights[i * 4 + k];
                var j = suit.Joints[i * 4 + k];
                if (w <= 1e-5f || j is < 0 or > 255)
                    continue;
                joints |= (uint)j << (8 * k);
                weights |= (uint)Math.Clamp((int)Math.Round(w * 255.0), 0, 255) << (8 * k);
            }
            vertices[i] = new MeshVertex
            {
                X = frozen.Positions[i * 3], Y = frozen.Positions[i * 3 + 1], Z = frozen.Positions[i * 3 + 2],
                Nx = frozen.Normals[i * 3], Ny = frozen.Normals[i * 3 + 1], Nz = frozen.Normals[i * 3 + 2],
                Color = frozen.Colors[i],
                Lx = BitConverter.UInt32BitsToSingle(joints), Ly = BitConverter.UInt32BitsToSingle(weights), Lz = 0f,
                Material = frozen.Materials[i],
                U = frozen.Tex[i * 3], V = frozen.Tex[i * 3 + 1], Layer = frozen.Tex[i * 3 + 2],
            };
        }
        return new StaticMesh { Vertices = vertices, Indices = [.. frozen.Indices.Select(i => (uint)i)] };
    }

    /// <summary>APOAPSIS_PEAU_CPU=1 : déformation des personnages sur le processeur (comparaison).</summary>
    private static readonly bool CpuSkin = Environment.GetEnvironmentVariable("APOAPSIS_PEAU_CPU") == "1";

    /// <summary>
    /// Personnage déformé sur le GPU : la peau reste chargée, seules les matrices des os partent
    /// chaque frame ; false (et rien n'est ajouté) s'il n'y a plus de place pour ses os.
    /// </summary>
    private static bool AddSkinnedGpu(SceneView scene, Models.SkinnedModel suit, DVec3 center, DQuat q, double[][] skin)
    {
        var bones = skin.Length;
        if (CpuSkin || bones > 256 || scene.StaticDraws.Count >= SceneView.MaxStatics
            || SceneView.StaticSlot + scene.StaticDraws.Count + 1 + scene.BoneSlotsUsed + bones > SceneView.LightDirSlot - 8)
            return false;
        var rows = new System.Numerics.Vector4[bones * 3];
        for (var b = 0; b < bones; b++)
        {
            var m = skin[b];
            rows[b * 3] = new((float)m[0], (float)m[4], (float)m[8], (float)m[12]);
            rows[b * 3 + 1] = new((float)m[1], (float)m[5], (float)m[9], (float)m[13]);
            rows[b * 3 + 2] = new((float)m[2], (float)m[6], (float)m[10], (float)m[14]);
        }
        var index = scene.StaticDraws.Count;
        static System.Numerics.Vector3 F(DVec3 v) => new((float)v.X, (float)v.Y, (float)v.Z);
        scene.StaticDraws.Add((Skins.GetValue(suit, BuildSkin), F(center * 1e-3), F(q.Rotate(DVec3.UnitX)), F(q.Rotate(DVec3.UnitY)), F(q.Rotate(DVec3.UnitZ)), true, true));
        scene.StaticBones[index] = rows;
        scene.BoneSlotsUsed += bones;
        return true;
    }

    /// <summary>Ajoute un modèle articulé : chaque sommet est déformé par ses influences (sur le GPU si possible).</summary>
    public static void AddSkinned(SceneView scene, Models.SkinnedModel suit, DVec3 center, DQuat q, double[][] skin)
    {
        if (AddSkinnedGpu(scene, suit, center, q, skin))
            return;
        var model = suit.Mesh;
        var count = model.Positions.Count;
        if (scene.MeshVertexCount + count > SceneView.MaxMeshVertices
            || scene.MeshIndexCount + model.Indices.Count > SceneView.MaxMeshIndices)
            return;

        var (ax, ay, az) = (q.Rotate(DVec3.UnitX), q.Rotate(DVec3.UnitY), q.Rotate(DVec3.UnitZ));
        float m00 = (float)ax.X, m10 = (float)ax.Y, m20 = (float)ax.Z;
        float m01 = (float)ay.X, m11 = (float)ay.Y, m21 = (float)ay.Z;
        float m02 = (float)az.X, m12 = (float)az.Y, m22 = (float)az.Z;
        const float km = 1f / 1000f;
        float cx = (float)(center.X * 1e-3), cy = (float)(center.Y * 1e-3), cz = (float)(center.Z * 1e-3);

        var frozen = model.Frozen();
        var pos = frozen.Positions;
        var nrm = frozen.Normals;
        var colors = frozen.Colors;
        var materials = frozen.Materials;
        var tex = frozen.Tex;
        var joints = suit.Joints;
        var weights = suit.Weights;
        if (Environment.GetEnvironmentVariable("APOAPSIS_SUIT_DEBUG") == "1" && !_suitLogged)
        {
            _suitLogged = true;
            var m = skin[joints[0]];
            Console.WriteLine($"[scaphandre] sommet 0 repos ({pos[0]:0.000}, {pos[1]:0.000}, {pos[2]:0.000}) " +
                              $"articulation {joints[0]} poids {weights[0]:0.00}");
            Console.WriteLine("[scaphandre] matrice " + string.Join(",", m.Select(v => v.ToString("0.0000"))));
            foreach (var b in new[] { 6, 8, 9, 10, 32 })
            {
                var mb = skin[b];
                Console.WriteLine($"[scaphandre] {suit.Rig.Names[b]} |x|={Math.Sqrt(mb[0]*mb[0]+mb[1]*mb[1]+mb[2]*mb[2]):0.000} " +
                                  $"|y|={Math.Sqrt(mb[4]*mb[4]+mb[5]*mb[5]+mb[6]*mb[6]):0.000} " +
                                  $"|z|={Math.Sqrt(mb[8]*mb[8]+mb[9]*mb[9]+mb[10]*mb[10]):0.000} " +
                                  $"t=({mb[12]:0.00},{mb[13]:0.00},{mb[14]:0.00})");
            }
        }
        var vertices = scene.MeshVertices;
        var start = scene.MeshVertexCount;
        // Peau déformée sommet par sommet : par blocs sur tous les cœurs (~33 000 sommets par personnage).
        Parallel.For(0, (count + SkinBlock - 1) / SkinBlock, b =>
        {
        for (var i = b * SkinBlock; i < Math.Min(count, (b + 1) * SkinBlock); i++)
        {
            double x0 = pos[i * 3], y0 = pos[i * 3 + 1], z0 = pos[i * 3 + 2];
            double nx0 = nrm[i * 3], ny0 = nrm[i * 3 + 1], nz0 = nrm[i * 3 + 2];
            double x = 0, y = 0, z = 0, nx = 0, ny = 0, nz = 0;
            var total = 0.0;
            for (var k = 0; k < 4; k++)
            {
                var w = weights[i * 4 + k];
                if (w <= 1e-5)
                    continue;
                var bone = skin[joints[i * 4 + k]];
                total += w;
                x += w * (bone[0] * x0 + bone[4] * y0 + bone[8] * z0 + bone[12]);
                y += w * (bone[1] * x0 + bone[5] * y0 + bone[9] * z0 + bone[13]);
                z += w * (bone[2] * x0 + bone[6] * y0 + bone[10] * z0 + bone[14]);
                nx += w * (bone[0] * nx0 + bone[4] * ny0 + bone[8] * nz0);
                ny += w * (bone[1] * nx0 + bone[5] * ny0 + bone[9] * nz0);
                nz += w * (bone[2] * nx0 + bone[6] * ny0 + bone[10] * nz0);
            }
            if (total < 1e-5)
            {
                x = x0; y = y0; z = z0;
                nx = nx0; ny = ny0; nz = nz0;
            }
            var len = Math.Sqrt(nx * nx + ny * ny + nz * nz);
            if (len > 1e-12)
            {
                nx /= len; ny /= len; nz /= len;
            }
            vertices[start + i] = new MeshVertex
            {
                X = cx + (float)(m00 * x + m01 * y + m02 * z) * km,
                Y = cy + (float)(m10 * x + m11 * y + m12 * z) * km,
                Z = cz + (float)(m20 * x + m21 * y + m22 * z) * km,
                Nx = (float)(m00 * nx + m01 * ny + m02 * nz),
                Ny = (float)(m10 * nx + m11 * ny + m12 * nz),
                Nz = (float)(m20 * nx + m21 * ny + m22 * nz),
                Color = colors[i],
                Lx = (float)x, Ly = (float)y, Lz = (float)z,
                Material = materials[i],
                U = tex[i * 3], V = tex[i * 3 + 1], Layer = tex[i * 3 + 2],
            };
        }
        });
        scene.MeshVertexCount += count;

        var indices = scene.MeshIndices;
        var at = scene.MeshIndexCount;
        foreach (var index in frozen.Indices)
            indices[at++] = (uint)(start + index);
        scene.MeshIndexCount = at;
    }

    private const int SkinBlock = 4_096;

    /// <summary>Ajoute la gouverne générée avec une aile autour de sa vraie charnière.</summary>
    public static void AddProceduralControl(SceneView scene, PartModel wing, DVec3 center, DQuat q,
        double deflection = 0.0, double glow = 0.0, DQuat? partFrame = null)
    {
        if (wing.ControlSurface is not { } flap)
            return;
        var hinge = center + q.Rotate(wing.ControlHinge);
        AddModel(scene, flap, hinge, q * DQuat.FromAxisAngle(DVec3.UnitX, deflection), glow, partFrame);
    }

    /// <summary>Flamme d'un jet (relatif à la caméra) : sort de <paramref name="exit"/> dans la direction <paramref name="direction"/>.</summary>
    public static void AddFlame(SceneView scene, DVec3 exit, DVec3 direction, double radius, double length, uint color)
    {
        var d = direction.Normalized();
        AddFrustum(scene, exit + d * (length * 0.5), DQuat.FromTo(DVec3.UnitY, -d), radius * 0.15, radius, length, color);
    }

    /// <summary>Allure d'une flamme : gaine extérieure (et si on la dessine), cœur, losanges de choc, proportions.</summary>
    private readonly record struct PlumeLook(uint Outer, uint Inner, uint Diamond, bool Sheath, bool Diamonds, double Length, double Width, double Core);

    /// <summary>
    /// Flamme selon les ergols : kérosène orange et longue (F-1), hydrogène presque invisible avec ses losanges de choc
    /// (J-2, SSME), hypergoliques pâles et courts (SPS, LM, OMS), poudre blanche éclatante, réacteur discret sauf en
    /// postcombustion (anneaux), nucléaire bleuté.
    /// </summary>
    private static PlumeLook Plume(EngineModule engine, Vessel vessel, double power)
    {
        var p = (float)power;
        static uint E(float r, float g, float b) => MeshVertex.Rgba(r, g, b, 0f);
        return engine.PlumeKind switch
        {
            "hydrolox" => new(E(0.45f, 0.5f, 0.95f), E(0.8f, 0.85f, 1f), E(1f, 0.85f, 0.95f), vessel.PressureAtm < 0.3, true, 0.8, 0.7, 0.28),
            "hypergolique" => new(E(1f, 0.68f, 0.55f), E(1f, 0.88f, 0.78f), E(1f, 0.9f, 0.8f), true, false, 0.6, 0.85, 0.3),
            "solide" => new(E(1f, 0.9f, 0.62f), E(1f, 1f, 0.95f), E(1f, 1f, 0.9f), true, false, 1.5, 1.15, 0.5),
            "methalox" => new(E(0.55f, 0.55f, 1f), E(0.85f, 0.85f, 1f), E(1f, 0.9f, 1f), true, true, 0.9, 0.85, 0.35),
            "nucleaire" => new(E(0.6f, 0.75f, 1f), E(0.9f, 0.95f, 1f), E(1f, 1f, 1f), true, false, 1.2, 0.6, 0.4),
            "reacteur" when vessel.AfterburnerOn && engine.AfterburnerThrust > 1.0 =>
                new(E(1f, 0.55f + 0.1f * p, 0.25f), E(0.75f, 0.8f, 1f), E(1f, 0.75f, 0.45f), true, true, 0.75, 0.75, 0.45),
            "reacteur" => new(E(0.55f, 0.45f, 0.4f), E(0.7f, 0.55f, 0.45f), E(1f, 1f, 1f), false, false, 0.35, 0.6, 0.35),
            _ => new(E(1f, 0.5f + 0.2f * p, 0.18f), E(1f, 0.95f, 0.72f), E(1f, 0.97f, 0.8f), true, true, 1.0, 1.0, 0.35),
        };
    }

    private static readonly Dictionary<int, PartModel> FanBlades = [];
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<EngineModule, double[]> FanPhase = new();

    /// <summary>Soufflante d'un réacteur : 14 pales sur un moyeu à l'entrée d'air, qui tournent avec le régime.</summary>
    private static void AddFan(SceneView scene, Vessel vessel, Part part, EngineModule engine, DVec3 center, DQuat q)
    {
        var radius = Math.Max(part.RadiusTop > 0.0 ? part.RadiusTop : part.Radius, 0.2) * 0.82;
        var key = (int)Math.Round(radius * 100.0);
        PartModel blades;
        lock (FanBlades)
        {
            if (!FanBlades.TryGetValue(key, out blades!))
            {
                blades = new PartModel();
                var metal = PartModel.Color(0.55, 0.57, 0.6, Finish.Metal);
                for (var k = 0; k < 14; k++)
                {
                    var a = k * 2.0 * Math.PI / 14.0;
                    var (sn, cs) = Math.SinCos(a);
                    var radial = new DVec3(cs, 0.0, sn);
                    var tangent = new DVec3(-sn, 0.0, cs);
                    // Pale vrillée : un peu inclinée dans le sens de rotation.
                    var y = (DVec3.UnitY * 0.8 + tangent * 0.6).Normalized();
                    blades.Box(radial * (radius * 0.55), (radial, y, radial.Cross(y)), new DVec3(radius * 0.8, radius * 0.22, 0.015), metal);
                }
                blades.Lathe([(radius * 0.25, -0.05), (radius * 0.02, radius * 0.35)], PartModel.Color(0.2, 0.2, 0.22, Finish.Metal), segs: 16);
                FanBlades[key] = blades;
            }
        }
        var phase = FanPhase.GetValue(engine, _ => [0.0, System.Diagnostics.Stopwatch.GetTimestamp()]);
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        var dt = Math.Clamp((now - phase[1]) / System.Diagnostics.Stopwatch.Frequency, 0.0, 0.1);
        phase[1] = now;
        // Plein régime : environ 40 tours par seconde, ralenti visible ; moulinet au vent sinon.
        var rps = engine.Active ? 2.0 + 38.0 * Math.Max(engine.Rpm, 0.0) : Math.Min(vessel.AirSpeed / 20.0, 3.0);
        phase[0] = (phase[0] + rps * dt * 2.0 * Math.PI) % (2.0 * Math.PI);
        var face = new DVec3(0.0, part.Height * 0.5 - 0.12, 0.0);
        AddModel(scene, blades, center + q.Rotate(face), q * DQuat.FromAxisAngle(DVec3.UnitY, phase[0]));
    }

    /// <summary>
    /// Plasma de rentrée : traînées émissives dans le sens du vent autour de la face
    /// exposée, d'autant plus longues et chaudes que le flux thermique est fort.
    /// </summary>
    private static void AddPlasma(Vessel vessel, DVec3 origin, SceneView scene)
    {
        var intensity = vessel.PlasmaIntensity;
        if (intensity <= 0.0 || vessel.RelativeWind.LengthSquared() < 1.0)
            return;

        var downstream = vessel.RelativeWind.Normalized();
        var q = DQuat.FromTo(DVec3.UnitY, downstream);
        var radius = vessel.Parts.Max(p => p.MaxRadius) * (1.05 + 0.25 * intensity);
        var length = radius * (2.0 + 8.0 * intensity);
        var side = downstream.AnyPerpendicular().Normalized();
        var other = downstream.Cross(side);
        var hot = MeshVertex.Rgba(1f, (float)(0.5 + 0.35 * intensity), (float)(0.18 + 0.2 * intensity), 0f);
        for (var k = 0; k < 10; k++)
        {
            var (s, c) = Math.SinCos(k * Math.PI / 5.0);
            var start = origin + (side * c + other * s) * radius;
            AddFrustum(scene, start + downstream * (length * 0.5), q, 0.12 * radius * intensity + 0.05, 0.01, length, hot);
        }

        // Onde de choc devant le bouclier : calotte incandescente détachée de la face au vent, plus blanche quand
        // le flux est fort.
        var upstream = -downstream;
        var white = MeshVertex.Rgba(1f, (float)(0.62 + 0.33 * intensity), (float)(0.35 + 0.5 * intensity), 0f);
        AddFrustum(scene, origin + upstream * (radius * (0.75 + 0.1 * intensity)), DQuat.FromTo(DVec3.UnitY, upstream),
            radius * 1.02, radius * (0.55 - 0.2 * intensity), radius * 0.18, white);

        // Vue de loin : une lueur qui garde quelques pixels, comme une étoile filante (jusqu'à des centaines de km).
        var distance = origin.Length();
        var glow = Math.Max(radius * 2.5, distance * scene.PixelAngle * 6.0 * intensity);
        if (glow > radius * 2.5)
        {
            static System.Numerics.Vector3 F(DVec3 v) => new((float)v.X, (float)v.Y, (float)v.Z);
            AddLight(scene, origin, F(side), F(other), F(downstream), glow, MeshVertex.Rgba(1f, (float)(0.55 + 0.3 * intensity), 0.3f, 0f));
        }
    }

    /// <summary>Voile de parachute : dôme (trois troncs de cône) et huit suspentes.</summary>
    private static void AddCanopy(SceneView scene, DVec3 anchor, DVec3 wind, double area)
    {
        if (area <= 0.0)
            return;
        var up = wind.LengthSquared() > 0.25 ? wind.Normalized() : DVec3.UnitY;
        var q = DQuat.FromTo(DVec3.UnitY, up);
        var r = Math.Sqrt(area / Math.PI);
        var baseCenter = anchor + up * (r * 2.2 + 3.0);
        var cloth = MeshVertex.Rgba(0.95f, 0.45f, 0.1f);
        var white = MeshVertex.Rgba(0.92f, 0.9f, 0.85f);

        // Dôme : rayon r → 0 en trois tranches, alternance de couleurs.
        var heights = new[] { 0.0, 0.35, 0.65, 0.8 };
        var radii = new[] { 1.0, 0.85, 0.5, 0.0 };
        for (var i = 0; i < 3; i++)
        {
            var h0 = heights[i] * r;
            var h1 = heights[i + 1] * r;
            var c = baseCenter + up * ((h0 + h1) * 0.5);
            AddFrustum(scene, c, q, radii[i] * r, radii[i + 1] * r, h1 - h0, i % 2 == 0 ? cloth : white);
        }

        // Suspentes : du point d'attache au bord du dôme.
        var side = up.AnyPerpendicular().Normalized();
        var other = up.Cross(side);
        for (var k = 0; k < 8; k++)
        {
            var (s, co) = Math.SinCos(k * Math.PI / 4.0);
            var rim = baseCenter + (side * co + other * s) * r;
            var line = rim - anchor;
            var len = line.Length();
            AddFrustum(scene, anchor + line * 0.5, DQuat.FromTo(DVec3.UnitY, line / len), 0.04, 0.04, len, white);
        }
    }

    /// <summary>Tronc de cône d'axe local +Y, rayons bas/haut, fermé aux deux bouts.</summary>
    /// <summary>
    /// Roue d'une pièce posée en (<paramref name="position"/>, <paramref name="rotation"/>) dans le
    /// repère du vaisseau, ce repère étant placé en <paramref name="origin"/> (relatif à la caméra)
    /// et tourné par <paramref name="attitude"/> : jambe et roue (<see cref="Vessel.WheelFrame(DVec3, DQuat, double, WheelModule)"/>),
    /// plus le bras d'essieu d'une roue de flanc. Sert en vol et à l'atelier.
    /// </summary>
    public static void AddWheel(SceneView scene, WheelModule wheel, DVec3 position, DQuat rotation, double sizeX, DVec3 origin, DQuat attitude)
    {
        var (mount, leg, fore, side) = Vessel.WheelFrame(position, rotation, sizeX, wheel);
        var center = origin + attitude.Rotate(position);
        var top = origin + attitude.Rotate(mount);
        var (legW, foreW) = (attitude.Rotate(leg), attitude.Rotate(fore));
        if (side)
        {
            // Bras d'essieu du boîtier de la pièce au haut de la jambe, et sa bride.
            var arm = top - center;
            if (arm.Length() > 0.02)
            {
                var armRot = DQuat.FromTo(DVec3.UnitY, arm.Normalized());
                AddFrustum(scene, (center + top) * 0.5, armRot, 0.07, 0.06, arm.Length(), MeshVertex.Rgba(0.3f, 0.3f, 0.32f, 0.85f), PartModel.Mat.Brushed);
                AddFrustum(scene, top, armRot, 0.1, 0.1, 0.05, MeshVertex.Rgba(0.2f, 0.2f, 0.22f, 0.85f), PartModel.Mat.Brushed);
            }
        }
        if (wheel.Motor > 0.0)
        {
            // Roue de rover : pneu vertical (essieu horizontal, tourné vers l'extérieur) quelle que soit
            // l'inclinaison de la pièce, suspension à double triangle.
            var upW = attitude.Rotate(DVec3.UnitZ);
            var axleW = foreW.Cross(upW).Normalized();
            if (axleW.Dot(legW) < 0.0 && Math.Abs(axleW.Dot(legW)) > 1e-3)
                axleW = -axleW;
            AddGear(scene, top, legW, foreW, axleW, wheel, upW);
            return;
        }
        AddGear(scene, top, legW, foreW, foreW.Cross(legW).Normalized(), wheel);
    }

    /// <summary>
    /// Train d'atterrissage : fût supérieur peint, tige chromée qui rentre avec la
    /// compression, compas (deux bras articulés), fourche et essieu, pneus arrondis
    /// (trois bandes), jantes à moyeu et enjoliveur ; roues jumelées pour les gros trains.
    /// </summary>
    private static void AddGear(SceneView scene, DVec3 center, DVec3 dir, DVec3 fore, DVec3 axle, WheelModule wheel, DVec3? roverUp = null)
    {
        // Train d'avion qui rentre ou sort : la jambe pivote vers l'avant autour de sa charnière (axe de l'essieu), de
        // 85° une fois rentrée, et la roue monte dans son logement ; un rover garde sa suspension qui se replie.
        var extension = wheel.Extension;
        if (roverUp is null && extension < 1.0)
        {
            var swing = DQuat.FromAxisAngle(axle, (1.0 - extension) * 85.0 * Math.PI / 180.0);
            if (swing.Rotate(dir).Dot(fore) < 0.0)
                swing = DQuat.FromAxisAngle(axle, -(1.0 - extension) * 85.0 * Math.PI / 180.0);
            (dir, fore) = (swing.Rotate(dir), swing.Rotate(fore));
            extension = 1.0;
        }
        var length = Math.Max((wheel.Grounded ? wheel.Reach - wheel.Compression - wheel.WheelRadius : wheel.Strut) * extension, 0.05);
        var full = Math.Max(wheel.Strut * extension, length);
        var r = wheel.WheelRadius;
        var strutR = Math.Clamp(r * 0.16, 0.04, 0.12);
        var legRot = DQuat.FromTo(DVec3.UnitY, dir);
        var paint = MeshVertex.Rgba(0.78f, 0.79f, 0.8f, 1f);
        var chrome = MeshVertex.Rgba(0.86f, 0.87f, 0.9f, 0.85f);
        var dark = MeshVertex.Rgba(0.2f, 0.2f, 0.22f, 0.85f);

        if (roverUp is { } up)
            RoverSuspension(scene, center, center + dir * length, up, fore, axle, r);
        else
        {
        // Fût (fixe, 60 % de la jambe déployée) et tige coulissante jusqu'à l'essieu.
        var cylinder = full * 0.6;
        AddFrustum(scene, center + dir * (cylinder * 0.5), legRot, strutR, strutR * 1.1, cylinder, paint, PartModel.Mat.Brushed);
        var rodStart = cylinder * 0.85;
        var rod = Math.Max(length - rodStart, 0.05);
        AddFrustum(scene, center + dir * (rodStart + rod * 0.5), legRot, strutR * 0.7, strutR * 0.7, rod, chrome, PartModel.Mat.Brushed);
        // Compas : deux bras du fût à la fourche, coudés vers l'avant.
        var top = center + dir * (cylinder * 0.7);
        var bottom = center + dir * (length - r * 0.15);
        var knee = (top + bottom) * 0.5 + fore * (strutR * 2.5);
        foreach (var (a, b) in new[] { (top, knee), (knee, bottom) })
        {
            var mid = (a + b) * 0.5;
            AddFrustum(scene, mid, DQuat.FromTo(DVec3.UnitY, (b - a).Normalized()), strutR * 0.3, strutR * 0.3, (b - a).Length(), dark, PartModel.Mat.Brushed);
        }

        }

        // Essieu et roues (jumelées si la roue est grosse).
        var hub = center + dir * length;
        var width = Math.Clamp(r * 0.6, 0.12, 0.45);
        var twin = r > 0.42;
        var axleRot = DQuat.FromTo(DVec3.UnitY, axle);
        var spread = twin ? width * 0.65 : 0.0;
        AddFrustum(scene, hub, axleRot, strutR * 0.5, strutR * 0.5, (twin ? spread * 2.0 + width : width) * 1.15, dark, PartModel.Mat.Brushed);
        foreach (var offset in twin ? new[] { -spread, spread } : new[] { 0.0 })
        {
            var c = hub + axle * offset;
            var tire = MeshVertex.Rgba(0.07f, 0.07f, 0.08f, 0.66f);
            // Plan du pneu : perpendiculaire à l'essieu (la jambe pour un train, la verticale pour un rover) ;
            // bandes de roulement et écrous tournent avec la roue.
            var radialX = roverUp is { } vertical ? -vertical : dir;
            var (sinSpin, cosSpin) = Math.SinCos(wheel.Spin);
            var spinFore = fore * cosSpin - radialX * sinSpin;
            radialX = radialX * cosSpin + fore * sinSpin;
            AddRoundedTire(scene, c, axle, radialX, spinFore, r, width * 0.36, tire);
            if (wheel.Motor > 0.0)
                AddTread(scene, c, axle, radialX, spinFore, r, width, tire);
            AddFrustum(scene, c, axleRot, r * 0.62, r * 0.62, width * 1.02, MeshVertex.Rgba(0.72f, 0.73f, 0.76f, 0.85f), PartModel.Mat.Brushed);
            AddFrustum(scene, c, axleRot, r * 0.28, r * 0.28, width * 1.08, MeshVertex.Rgba(0.45f, 0.46f, 0.5f, 0.85f), PartModel.Mat.Brushed);
            // Jante : écrous du moyeu (et, roue motrice, le carter du moteur-roue à ailettes).
            for (var k = 0; k < 6; k++)
            {
                var (s, co) = Math.SinCos(k * Math.PI / 3.0);
                foreach (var face in new[] { -1.0, 1.0 })
                    AddFrustum(scene, c + (radialX * co + spinFore * s) * (r * 0.2) + axle * (face * width * 0.55), axleRot,
                        r * 0.035, r * 0.03, width * 0.04, MeshVertex.Rgba(0.82f, 0.83f, 0.86f, 0.85f), PartModel.Mat.Brushed);
            }
            if (wheel.Motor > 0.0)
                for (var k = 0; k < 10; k++)
                {
                    var (s, co) = Math.SinCos(k * Math.PI / 5.0);
                    var radial = (roverUp is { } vu2 ? -vu2 : dir) * co + fore * s;
                    AddBox(scene, c + radial * (r * 0.45), DQuat.FromBasis(radial, axle, radial.Cross(axle)), r * 0.3, width * 1.06, r * 0.04,
                        MeshVertex.Rgba(0.35f, 0.36f, 0.38f, 0.85f));
                }
        }
    }

    /// <summary>
    /// Suspension de rover entre le point d'attache <paramref name="top"/> (flanc du châssis) et le moyeu
    /// <paramref name="hub"/> : porte-moyeu, double triangle (deux bras supérieurs, deux inférieurs) articulé
    /// sur des chapes, combiné ressort-amortisseur jaune incliné du support haut au triangle inférieur,
    /// câble d'alimentation du moteur-roue.
    /// </summary>
    private static void RoverSuspension(SceneView scene, DVec3 top, DVec3 hub, DVec3 up, DVec3 fore, DVec3 axle, double r)
    {
        var steel = MeshVertex.Rgba(0.32f, 0.33f, 0.36f, 0.85f);
        var bright = MeshVertex.Rgba(0.75f, 0.76f, 0.78f, 0.85f);
        var spring = MeshVertex.Rgba(0.95f, 0.72f, 0.1f, 0.6f);
        void Tube(DVec3 a, DVec3 b, double radius, uint color)
        {
            var d = b - a;
            if (d.Length() > 1e-3)
                AddFrustum(scene, (a + b) * 0.5, DQuat.FromTo(DVec3.UnitY, d.Normalized()), radius, radius, d.Length(), color, PartModel.Mat.Brushed);
        }
        var width = Math.Clamp(r * 0.6, 0.12, 0.45);
        var twin = r > 0.42;
        var inner = hub - axle * ((twin ? width * 1.2 : width * 0.6) + 0.05);   // face intérieure de la roue
        var spread = Math.Clamp(r * 0.5, 0.18, 0.4);
        // Porte-moyeu vertical et ses rotules.
        var (kTop, kBottom) = (inner + up * (r * 0.4), inner - up * (r * 0.32));
        AddBox(scene, inner, DQuat.FromBasis(axle, up, axle.Cross(up)), 0.09, r * 0.85, 0.16, steel);
        // Chapes sur le châssis, puis bras (deux par triangle).
        var (cTop, cBottom) = (top + up * (r * 0.32), top - up * (r * 0.28));
        foreach (var (pivot, knuckle) in new[] { (cTop, kTop), (cBottom, kBottom) })
            foreach (var f in new[] { -1.0, 1.0 })
            {
                var root = pivot + fore * (f * spread);
                AddBox(scene, root, DQuat.FromBasis(axle, up, axle.Cross(up)), 0.08, 0.1, 0.12, steel);
                Tube(root, knuckle, 0.028, bright);
            }
        // Combiné ressort-amortisseur : du support au-dessus du châssis au milieu du triangle inférieur.
        var (sa, sb) = (top + up * (r * 0.75) + axle * 0.05, (cBottom + kBottom) * 0.5 + up * 0.04);
        Tube(sa, sb, 0.035, steel);
        var along = sb - sa;
        var coils = 9;
        for (var k = 1; k < coils; k++)
        {
            var at = sa + along * (0.15 + 0.6 * k / coils);
            AddFrustum(scene, at, DQuat.FromTo(DVec3.UnitY, along.Normalized()), 0.075, 0.075, 0.022, spring, PartModel.Mat.Brushed);
        }
        AddBox(scene, sa, DQuat.FromBasis(axle, up, axle.Cross(up)), 0.14, 0.08, 0.14, steel);
        // Câble d'alimentation (gaine noire) du châssis au moteur-roue.
        Tube(top + fore * 0.05, inner + fore * 0.05, 0.015, MeshVertex.Rgba(0.08f, 0.08f, 0.09f, 0.7f));
    }

    /// <summary>Sculptures d'un pneu tout-terrain : pavés en chevrons sur la bande de roulement.</summary>
    private static void AddTread(SceneView scene, DVec3 center, DVec3 axle, DVec3 radialX, DVec3 radialY, double r, double width, uint color)
    {
        const int lugs = 22;
        for (var i = 0; i < lugs; i++)
        {
            var a = 2.0 * Math.PI * i / lugs;
            var radial = radialX * Math.Cos(a) + radialY * Math.Sin(a);
            var along = radialY * Math.Cos(a) - radialX * Math.Sin(a);
            // Deux pavés par rangée, en chevron, sur le sommet de la bande seulement : le pneu est
            // rond en section, un pavé aussi large que lui dépasserait des épaules.
            var tube = width * 0.36;
            foreach (var half in new[] { -1.0, 1.0 })
            {
                var tilt = DQuat.FromAxisAngle(radial, half * 0.4);
                var lug = (tilt * DQuat.FromBasis(along, radial, axle)).Normalized();
                AddBox(scene, center + radial * (r - r * 0.012) + axle * (half * tube * 0.32) + along * (half * r * 0.03), lug,
                    r * 0.07, r * 0.045, tube * 0.6, color);
            }
        }
    }

    /// <summary>Pneu torique : flancs bombés plutôt qu'un cylindre à arêtes vives.</summary>
    private static void AddRoundedTire(SceneView scene, DVec3 center, DVec3 axle, DVec3 radialX, DVec3 radialY,
        double outerRadius, double tubeRadius, uint color)
    {
        const int around = 36, section = 12;
        var major = Math.Max(outerRadius - tubeRadius, outerRadius * 0.55);
        var first = scene.MeshVertexCount;
        if (first + around * section > SceneView.MaxMeshVertices || scene.MeshIndexCount + around * section * 6 > SceneView.MaxMeshIndices)
            return;
        for (var i = 0; i < around; i++)
        {
            var a = 2.0 * Math.PI * i / around;
            var radial = radialX * Math.Cos(a) + radialY * Math.Sin(a);
            for (var j = 0; j < section; j++)
            {
                var b = 2.0 * Math.PI * j / section;
                var normal = radial * Math.Cos(b) + axle * Math.Sin(b);
                var point = radial * (major + tubeRadius * Math.Cos(b)) + axle * (tubeRadius * Math.Sin(b));
                Add(scene, center, DQuat.Identity, point, normal, color);
                scene.MeshVertices[scene.MeshVertexCount - 1].Material = PartModel.Mat.Tire;
            }
        }
        for (var i = 0; i < around; i++)
            for (var j = 0; j < section; j++)
            {
                var a = first + i * section + j;
                var b = first + ((i + 1) % around) * section + j;
                var c = first + ((i + 1) % around) * section + (j + 1) % section;
                var d = first + i * section + (j + 1) % section;
                scene.MeshIndices[scene.MeshIndexCount++] = (uint)a;
                scene.MeshIndices[scene.MeshIndexCount++] = (uint)b;
                scene.MeshIndices[scene.MeshIndexCount++] = (uint)c;
                scene.MeshIndices[scene.MeshIndexCount++] = (uint)a;
                scene.MeshIndices[scene.MeshIndexCount++] = (uint)c;
                scene.MeshIndices[scene.MeshIndexCount++] = (uint)d;
            }
    }

    /// <summary>Tube de <paramref name="from"/> à <paramref name="to"/> (relatif à la caméra), rayon et couleur donnés.</summary>
    public static void AddTube(SceneView scene, DVec3 from, DVec3 to, double radius, uint color)
    {
        var d = to - from;
        if (d.LengthSquared() < 1e-9)
            return;
        AddFrustum(scene, (from + to) * 0.5, DQuat.FromTo(DVec3.UnitY, d.Normalized()), radius, radius, d.Length(), color, PartModel.Mat.Brushed);
    }

    private static void AddFrustum(SceneView scene, DVec3 center, DQuat q, double rBottom, double rTop, double height, uint color,
        uint material = 0)
    {
        var first = scene.MeshVertexCount;
        if (scene.MeshVertexCount + Segments * 4 + 2 > SceneView.MaxMeshVertices
            || scene.MeshIndexCount + Segments * 12 > SceneView.MaxMeshIndices)
            return;

        var h = height * 0.5;
        var slope = (rBottom - rTop) / Math.Max(height, 1e-6); // normale inclinée des flancs

        // Flancs : deux anneaux (normales lissées).
        var side = scene.MeshVertexCount;
        for (var i = 0; i < Segments; i++)
        {
            var a = i * 2.0 * Math.PI / Segments;
            var (s, c) = Math.SinCos(a);
            var normal = new DVec3(c, slope, s).Normalized();
            Add(scene, center, q, new DVec3(c * rBottom, -h, s * rBottom), normal, color);
            Add(scene, center, q, new DVec3(c * rTop, h, s * rTop), normal, color);
        }
        for (var i = 0; i < Segments; i++)
        {
            var j = (i + 1) % Segments;
            Tri(scene, side + i * 2, side + j * 2, side + i * 2 + 1);
            Tri(scene, side + i * 2 + 1, side + j * 2, side + j * 2 + 1);
        }

        // Fonds plats.
        Cap(scene, center, q, rBottom, -h, -1.0, color);
        Cap(scene, center, q, rTop, h, 1.0, color);
        for (var i = first; i < scene.MeshVertexCount; i++)
            scene.MeshVertices[i].Material = material;
    }

    private static void Cap(SceneView scene, DVec3 center, DQuat q, double radius, double y, double sign, uint color)
    {
        if (radius < 1e-3)
            return;

        var normal = new DVec3(0.0, sign, 0.0);
        var hub = scene.MeshVertexCount;
        Add(scene, center, q, new DVec3(0.0, y, 0.0), normal, color);
        for (var i = 0; i < Segments; i++)
        {
            var (s, c) = Math.SinCos(i * 2.0 * Math.PI / Segments);
            Add(scene, center, q, new DVec3(c * radius, y, s * radius), normal, color);
        }
        for (var i = 0; i < Segments; i++)
            Tri(scene, hub, hub + 1 + i, hub + 1 + (i + 1) % Segments);
    }

    /// <summary>
    /// Volet (28 % de la corde, au milieu de l'envergure, braqué de 30° au plus) et bec (12 %, 20°) d'une aile, dans son
    /// repère (X envergure, Y corde, Z portance) ; l'avant et le bas se lisent sur le vaisseau (ailes en miroir).
    /// </summary>
    private static void AddFlaps(SceneView scene, Vessel vessel, Part part, AeroSurfaceModule wing, DVec3 center)
    {
        var fwd = part.Rotation.RotateInverse(DVec3.UnitY).Y >= 0.0 ? 1.0 : -1.0;
        var down = part.Rotation.RotateInverse(-DVec3.UnitZ).Z >= 0.0 ? 1.0 : -1.0;
        var q = vessel.Attitude * part.Rotation;
        var color = MeshVertex.Rgba(0.72f, 0.74f, 0.78f, 1f);
        var thick = Math.Clamp(wing.Chord * 0.025, 0.03, 0.08);
        void Panel(double edge, double toward, double width, double degrees)
        {
            var angle = vessel.Flaps * degrees * Math.PI / 180.0;
            var dir = new DVec3(0.0, toward * Math.Cos(angle), down * Math.Sin(angle));
            var hinge = new DVec3(0.0, edge * wing.Chord * 0.5, 0.0);
            var at = hinge + dir * (width * 0.5);
            var basis = DQuat.FromBasis(DVec3.UnitX, dir, DVec3.UnitX.Cross(dir)).Normalized();
            AddBox(scene, center + q.Rotate(at), q * basis, wing.Span * 0.6, width, thick, color);
        }
        Panel(-fwd, -fwd, wing.Chord * 0.28, 30.0);
        Panel(fwd, fwd, wing.Chord * 0.12, 20.0);
    }

    private static void AddBox(SceneView scene, DVec3 center, DQuat q, double sx, double sy, double sz, uint color)
    {
        if (scene.MeshVertexCount + 24 > SceneView.MaxMeshVertices || scene.MeshIndexCount + 36 > SceneView.MaxMeshIndices)
            return;

        var half = new DVec3(sx * 0.5, sy * 0.5, sz * 0.5);
        for (var axis = 0; axis < 3; axis++)
        {
            for (var sign = -1; sign <= 1; sign += 2)
            {
                // Face perpendiculaire à « axis », côté « sign » : 4 coins.
                var u = (axis + 1) % 3;
                var v = (axis + 2) % 3;
                var normal = Axis(axis) * sign;
                var start = scene.MeshVertexCount;
                for (var k = 0; k < 4; k++)
                {
                    var cu = (k & 1) == 0 ? -1.0 : 1.0;
                    var cv = (k & 2) == 0 ? -1.0 : 1.0;
                    var p = Axis(axis) * (sign * half[axis]) + Axis(u) * (cu * half[u]) + Axis(v) * (cv * half[v]);
                    Add(scene, center, q, p, normal, color);
                }
                Tri(scene, start, start + 1, start + 3);
                Tri(scene, start, start + 3, start + 2);
            }
        }
    }

    /// <summary>
    /// Feu : petit cube émissif (la couleur porte alpha 0), orienté selon <paramref name="axes"/>
    /// (colonnes de rotation en float), centre en mètres relatifs à la caméra.
    /// </summary>
    public static void AddLight(SceneView scene, DVec3 center, System.Numerics.Vector3 ax, System.Numerics.Vector3 ay,
        System.Numerics.Vector3 az, double size, uint color)
    {
        if (scene.MeshVertexCount + 24 > SceneView.MaxMeshVertices || scene.MeshIndexCount + 36 > SceneView.MaxMeshIndices)
            return;
        var c = new System.Numerics.Vector3((float)(center.X * 1e-3), (float)(center.Y * 1e-3), (float)(center.Z * 1e-3));
        var h = (float)(size * 0.5e-3);
        var (hx, hy, hz) = (ax * h, ay * h, az * h);
        var vertices = scene.MeshVertices;
        foreach (var (n, u, v) in new[] { (hx, hy, hz), (-hx, hz, hy), (hy, hz, hx), (-hy, hx, hz), (hz, hx, hy), (-hz, hy, hx) })
        {
            var normal = System.Numerics.Vector3.Normalize(n);
            var start = scene.MeshVertexCount;
            var f = c + n;
            foreach (var p in new[] { f - u - v, f + u - v, f + u + v, f - u + v })
                vertices[scene.MeshVertexCount++] = new MeshVertex
                {
                    X = p.X, Y = p.Y, Z = p.Z, Nx = normal.X, Ny = normal.Y, Nz = normal.Z, Color = color, Layer = -1f,
                };
            Tri(scene, start, start + 1, start + 2);
            Tri(scene, start, start + 2, start + 3);
        }
    }

    private static DVec3 Axis(int i) => i switch { 0 => DVec3.UnitX, 1 => DVec3.UnitY, _ => DVec3.UnitZ };

    private static void Add(SceneView scene, DVec3 center, DQuat q, DVec3 local, DVec3 normal, uint color)
    {
        const double km = 1.0 / 1000.0;
        var p = (center + q.Rotate(local)) * km;
        var n = q.Rotate(normal);
        scene.MeshVertices[scene.MeshVertexCount++] = new MeshVertex
        {
            X = (float)p.X, Y = (float)p.Y, Z = (float)p.Z,
            Nx = (float)n.X, Ny = (float)n.Y, Nz = (float)n.Z,
            Color = color,
            Lx = (float)local.X, Ly = (float)local.Y, Lz = (float)local.Z,
            Layer = -1f,
        };
    }

    /// <summary>
    /// Plaque posée au sol (relative à la caméra, m) : rectangle de <paramref name="halfLength"/> × <paramref name="halfWidth"/>
    /// le long de <paramref name="along"/>, face vers <paramref name="up"/> (empreintes de roues).
    /// </summary>
    public static void AddPatch(SceneView scene, DVec3 center, DVec3 up, DVec3 along, double halfLength, double halfWidth, uint color)
    {
        if (scene.MeshVertexCount + 4 > SceneView.MaxMeshVertices || scene.MeshIndexCount + 6 > SceneView.MaxMeshIndices)
            return;
        var a = (along - up * along.Dot(up)).Normalized();
        var b = up.Cross(a);
        var first = scene.MeshVertexCount;
        foreach (var (x, y) in new[] { (-1.0, -1.0), (1.0, -1.0), (1.0, 1.0), (-1.0, 1.0) })
            Add(scene, center + a * (x * halfLength) + b * (y * halfWidth), DQuat.Identity, DVec3.Zero, up, color);
        Tri(scene, first, first + 1, first + 2);
        Tri(scene, first, first + 2, first + 3);
    }

    private static void Tri(SceneView scene, int a, int b, int c)
    {
        scene.MeshIndices[scene.MeshIndexCount++] = (uint)a;
        scene.MeshIndices[scene.MeshIndexCount++] = (uint)b;
        scene.MeshIndices[scene.MeshIndexCount++] = (uint)c;
    }
}
