using Apoapsis.Core;
using Apoapsis.Game;
using Xunit;

namespace Apoapsis.Tests;

/// <summary>VAB et hangar : pose en pile, pose radiale en symétrie, reprise, plan relu, départ sur piste.</summary>
public class EditorTests
{
    private static readonly PartCatalog Catalog = PartCatalog.LoadEmbedded();

    /// <summary>Projection de test : la caméra regarde le plan de face (+Z vers l'œil), 20 px par mètre.</summary>
    private static (double X, double Y)? Front(DVec3 p) => (p.X * 20.0, -p.Y * 20.0);

    private static CraftEditor Aurore()
    {
        var editor = new CraftEditor(Catalog);
        editor.Load(Craft.Catalog().First(c => c.Id == "aurore").Craft);
        return editor;
    }

    [Fact]
    public void Stack_Part_Snaps_Under_The_Lowest_Engine()
    {
        var editor = Aurore();
        var engine = editor.Parts.First(p => p.PartId == "engine_sirocco");
        var bottom = engine.Pos - DVec3.UnitY * engine.HalfHeight;
        Assert.Contains(editor.FreeNodes(), n => (n.Pos - bottom).Length() < 1e-6);

        editor.Grab("tank_t30");
        var screen = Front(bottom)!.Value;
        var placement = editor.FindPlacement(new DVec3(0, 0, 50), -DVec3.UnitZ, Front, screen);
        Assert.NotNull(placement);
        Assert.Equal(engine, placement!.Parent);
        var (_, pos, _) = Assert.Single(placement.Poses);
        var tank = Catalog.Template("tank_t30")!;
        Assert.Equal(bottom.Y - tank.Height * 0.5, pos.Y, 6);

        Assert.True(editor.Place(placement));
        Assert.Equal(11, editor.Parts.Count);
        Assert.DoesNotContain(editor.FreeNodes(), n => (n.Pos - bottom).Length() < 1e-6);
    }

    [Fact]
    public void Undo_And_Redo_Walk_Through_Placements_Moves_And_Deletions()
    {
        var editor = Aurore();
        var start = editor.Parts.Count;
        var engine = editor.Parts.First(p => p.PartId == "engine_sirocco");
        var bottom = engine.Pos - DVec3.UnitY * engine.HalfHeight;
        Assert.False(editor.CanUndo);

        // Pose d'une pièce neuve, annulée puis rétablie.
        editor.Grab("tank_t30");
        Assert.True(editor.Place(editor.FindPlacement(new DVec3(0, 0, 50), -DVec3.UnitZ, Front, Front(bottom)!.Value)!));
        Assert.Equal(start + 1, editor.Parts.Count);
        Assert.True(editor.Undo());
        Assert.Equal(start, editor.Parts.Count);
        Assert.True(editor.Redo());
        Assert.Equal(start + 1, editor.Parts.Count);
        Assert.False(editor.CanRedo);

        // Pièce reprise puis jetée : Ctrl+Z la remet en place, même pendant qu'on la tient.
        var tank = editor.Parts.Last(p => p.PartId == "tank_t30");
        editor.PickUp(tank);
        Assert.Equal(start, editor.Parts.Count);
        Assert.True(editor.Undo());
        Assert.Null(editor.Held);
        Assert.Equal(start + 1, editor.Parts.Count);

        editor.PickUp(editor.Parts.Last(p => p.PartId == "tank_t30"));
        editor.DropHeld();
        Assert.Equal(start, editor.Parts.Count);
        Assert.True(editor.Undo());
        Assert.Equal(start + 1, editor.Parts.Count);
        Assert.Equal("Aurore", editor.Name);

        // Une pièce neuve en main est simplement lâchée, sans toucher au vaisseau.
        editor.Grab("tank_t30");
        Assert.True(editor.Undo());
        Assert.Null(editor.Held);
        Assert.Equal(start + 1, editor.Parts.Count);
    }

    [Fact]
    public void Hand_Made_Staging_Survives_New_Placements_Until_Auto_Staging()
    {
        var editor = Aurore();
        var before = editor.StageNumbers();
        Assert.Equal(2, before.Count);
        var engine = editor.Parts.First(p => p.PartId == "engine_sirocco");
        var first = engine.Stage;

        // Le découpleur seul dans un nouvel étage allumé en dernier : trois étages, sans trou.
        var decoupler = editor.Parts.Single(p => p.Stage >= 0 && p.Stage != first && p.Template.Module<EngineModule>() is null);
        editor.SetStage([decoupler], -1);
        Assert.True(editor.ManualStaging);
        Assert.Equal([2, 1, 0], editor.StageNumbers());
        Assert.Equal((0, 2), (decoupler.Stage, engine.Stage));

        // Ordre d'allumage échangé ; une nouvelle pièce ne recalcule pas tout.
        editor.SwapStages(0, 2);
        Assert.Equal((2, 0), (decoupler.Stage, engine.Stage));
        var bottom = engine.Pos - DVec3.UnitY * engine.HalfHeight;
        editor.Grab("tank_t30");
        Assert.True(editor.Place(editor.FindPlacement(new DVec3(0, 0, 50), -DVec3.UnitZ, Front, Front(bottom)!.Value)!));
        Assert.Equal((2, 0), (decoupler.Stage, engine.Stage));

        // Les étages se voient dans le bilan, et le bouton automatique revient au calcul.
        var v = editor.Preview()!;
        Assert.Equal(3, StageStats.Compute(v.Parts).Stages.Count);
        editor.AutoStage();
        Assert.False(editor.ManualStaging);
        Assert.Equal(first, engine.Stage);
    }

    [Fact]
    public void Angle_Snap_Rounds_Radial_Poses_To_15_Degrees_Unless_Turned_Off()
    {
        var editor = Aurore();
        editor.Grab("fin_f3");
        // Rayon horizontal vers l'axe du grand réservoir, à 10° de +X.
        var a = 10.0 * Math.PI / 180.0;
        var from = new DVec3(Math.Cos(a), 0, -Math.Sin(a)) * 30.0 + new DVec3(0, -15, 0);
        var toAxis = new DVec3(-Math.Cos(a), 0, Math.Sin(a));

        double PoseAngle()
        {
            var (parent, pos, _) = Assert.Single(editor.FindPlacement(from, toAxis, Front, (0, 0))!.Poses);
            return Math.Atan2(-(pos.Z - parent.Pos.Z), pos.X - parent.Pos.X) * 180.0 / Math.PI;
        }

        Assert.Equal(15.0, PoseAngle(), 6);
        editor.Snap = false;
        Assert.Equal(10.0, PoseAngle(), 6);
    }

    [Fact]
    public void Alt_Click_Copies_A_Part_With_Its_Children_And_Fresh_Symmetry()
    {
        var editor = Aurore();
        editor.Symmetry = 4;
        editor.Grab("fin_f3");
        Assert.True(editor.Place(editor.FindPlacement(new DVec3(30, -15, 0), -DVec3.UnitX, Front, (0, 0))!));
        var fin = editor.Parts.Last(p => p.PartId == "fin_f3");
        var count = editor.Parts.Count;

        // Le moteur du bas et ce qui lui est accroché : copie en main, l'original reste.
        var engine = editor.Parts.First(p => p.PartId == "engine_sirocco");
        editor.Duplicate(engine);
        Assert.NotNull(editor.Held);
        Assert.Equal(count, editor.Parts.Count);
        Assert.Equal(engine.Subtree().Count(), editor.Held!.Subtree().Count());
        Assert.DoesNotContain(editor.Held.Subtree(), p => editor.Parts.Contains(p));

        // Un aileron en symétrie 4 : la symétrie revient à 4, nouveau groupe à la pose.
        editor.DropHeld();
        editor.Symmetry = 1;
        editor.Duplicate(fin);
        Assert.Equal(4, editor.Symmetry);
        Assert.True(editor.Place(editor.FindPlacement(new DVec3(30, -10, 0), -DVec3.UnitX, Front, (0, 0))!));
        Assert.Equal(count + 4, editor.Parts.Count);
        Assert.Equal(4, editor.Group(fin).Count);
        Assert.Equal(4, editor.Group(editor.Parts[^1]).Count);
        Assert.NotEqual(fin.Sym, editor.Parts[^1].Sym);
    }

    [Fact]
    public void Move_And_Rotate_Tools_Carry_Symmetric_Copies_And_Children()
    {
        var editor = Aurore();
        editor.Symmetry = 4;
        editor.Grab("fin_f3");
        Assert.True(editor.Place(editor.FindPlacement(new DVec3(30, -15, 0), -DVec3.UnitX, Front, (0, 0))!));
        var fins = editor.Group(editor.Parts.Last(p => p.PartId == "fin_f3"));
        Assert.Equal(4, fins.Count);
        var radii = fins.Select(f => new DVec3(f.Pos.X, 0, f.Pos.Z).Length()).ToList();
        var heights = fins.Select(f => f.Pos.Y).ToList();

        // Vers l'extérieur (+X local) d'un aileron : les quatre s'écartent du réservoir.
        var fin = fins[0];
        editor.MoveGroup(fin, fin.Rot.Rotate(DVec3.UnitX) * 0.5);
        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(radii[i] + 0.5, new DVec3(fins[i].Pos.X, 0, fins[i].Pos.Z).Length(), 6);
            Assert.Equal(heights[i], fins[i].Pos.Y, 6);
        }

        // Tangage de 30° autour du Z local : tous inclinés pareil, autour de leur point d'attache.
        var faces = fins.Select(CraftEditor.AttachPoint).ToList();
        editor.RotateGroup(fin, DVec3.UnitZ, Math.PI / 6);
        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(Math.Cos(Math.PI / 6), fins[i].Rot.Rotate(DVec3.UnitY).Y, 6);
            Assert.True((CraftEditor.AttachPoint(fins[i]) - faces[i]).Length() < 1e-9);
        }

        // Le moteur du bas emporte tout ce qui lui est accroché.
        var engine = editor.Parts.First(p => p.PartId == "engine_sirocco");
        var below = engine.Subtree().Skip(1).Select(p => p.Pos).ToList();
        editor.MoveGroup(engine, DVec3.UnitZ * 2.0);
        Assert.Equal(below.Select(p => p + DVec3.UnitZ * 2.0), engine.Subtree().Skip(1).Select(p => p.Pos));
    }

    [Fact]
    public void Held_Part_Rotation_Is_Applied_To_Stack_And_Radial_Poses()
    {
        var editor = Aurore();
        var engine = editor.Parts.First(p => p.PartId == "engine_sirocco");
        var bottom = engine.Pos - DVec3.UnitY * engine.HalfHeight;

        // Roulis de 90° en pile : l'axe reste celui de la porteuse, le nœud reste jointif.
        editor.Grab("tank_t30");
        editor.RotateHeld(DVec3.UnitY, Math.PI / 2);
        var stack = editor.FindPlacement(new DVec3(0, 0, 50), -DVec3.UnitZ, Front, Front(bottom)!.Value);
        var (_, pos, rot) = Assert.Single(stack!.Poses);
        Assert.Equal(bottom.Y - Catalog.Template("tank_t30")!.Height * 0.5, pos.Y, 6);
        Assert.True(rot.Rotate(DVec3.UnitY).Dot(engine.Rot.Rotate(DVec3.UnitY)) > 0.999);
        Assert.True(Math.Abs(rot.Rotate(DVec3.UnitX).Dot(engine.Rot.Rotate(DVec3.UnitZ))) > 0.999);

        // Tangage de 30° d'un aileron : son +Y n'est plus vers le nez.
        editor.Grab("fin_f3");
        Assert.Equal(DQuat.Identity, editor.HeldRotation);
        editor.RotateHeld(DVec3.UnitZ, Math.PI / 6);
        var radial = editor.FindPlacement(new DVec3(30, -15, 0), -DVec3.UnitX, Front, (0, 0));
        var (tankPart, finPos, finRot) = Assert.Single(radial!.Poses);
        Assert.Equal(Math.Cos(Math.PI / 6), finRot.Rotate(DVec3.UnitY).Y, 6);
        // Pivot au point d'attache : la face de l'aileron reste sur la coque (rayon 2 m).
        var face = finPos - finRot.Rotate(DVec3.UnitX) * Catalog.Template("fin_f3")!.SizeX * 0.5;
        Assert.Equal(2.0, new DVec3(face.X - tankPart.Pos.X, 0, face.Z - tankPart.Pos.Z).Length(), 3);

        // Posée puis reprise, une pièce en pile garde sa rotation.
        editor.Grab("tank_t30");
        editor.RotateHeld(DVec3.UnitY, Math.PI / 2);
        stack = editor.FindPlacement(new DVec3(0, 0, 50), -DVec3.UnitZ, Front, Front(bottom)!.Value);
        Assert.True(editor.Place(stack!));
        var tank = editor.Parts.Last(p => p.PartId == "tank_t30");
        editor.PickUp(tank);
        Assert.Equal(1.0, Math.Abs(editor.HeldRotation.Rotate(DVec3.UnitX).Dot(DVec3.UnitZ)), 6);
    }

    [Fact]
    public void Radial_Fins_Are_Placed_In_Fourfold_Symmetry_And_Picked_Up_Together()
    {
        var editor = Aurore();
        var before = editor.Parts.Count;
        editor.Symmetry = 4;
        editor.Grab("fin_f3");

        // Rayon horizontal vers le flanc du grand réservoir (rayon 2 m, centre en Y = -19,1).
        var placement = editor.FindPlacement(new DVec3(30, -15, 0), -DVec3.UnitX, Front, (0, 0));
        Assert.NotNull(placement);
        Assert.True(placement!.Radial);
        Assert.Equal(4, placement.Poses.Count);
        var fin = Catalog.Template("fin_f3")!;
        foreach (var (parent, pos, rot) in placement.Poses)
        {
            Assert.Equal("tank_t250", parent.PartId);
            var outward = rot.Rotate(DVec3.UnitX);
            var horizontal = new DVec3(pos.X - parent.Pos.X, 0, pos.Z - parent.Pos.Z);
            Assert.Equal(2.0 + fin.SizeX * 0.5, horizontal.Length(), 3);
            Assert.True(outward.Dot(horizontal.Normalized()) > 0.999, "l'aileron doit sortir de la surface");
            Assert.True(rot.Rotate(DVec3.UnitY).Y > 0.999, "l'aileron garde son +Y vers le nez");
        }

        Assert.True(editor.Place(placement));
        Assert.Equal(before + 4, editor.Parts.Count);

        // Reprendre l'un d'eux emporte les trois autres ; la symétrie revient à 4.
        editor.Symmetry = 1;
        var newFin = editor.Parts.Last(p => p.PartId == "fin_f3");
        editor.PickUp(newFin);
        Assert.Equal(before, editor.Parts.Count);
        Assert.Equal(4, editor.Symmetry);
        Assert.Equal(newFin, editor.Held);
    }

    [Fact]
    public void Edited_Craft_Round_Trips_And_Flies()
    {
        var editor = Aurore();
        editor.Symmetry = 2;
        editor.Grab("fin_f3");
        var placement = editor.FindPlacement(new DVec3(30, -15, 0), -DVec3.UnitX, Front, (0, 0));
        Assert.True(editor.Place(placement!));

        var craft = editor.ToCraft();
        Assert.Equal(12, craft.Parts.Count);
        for (var i = 0; i < craft.Parts.Count; i++)
            Assert.True(craft.Parts[i].Parent < i, "le parent précède l'enfant");

        // Texte du plan relu à l'identique (culture invariante), vaisseau constructible.
        var again = Craft.ParseOrThrow(craft.ToJson(), craft.Id);
        Assert.Equal(craft.Parts.Count, again.Parts.Count);
        Assert.Equal(craft.Parts[^1].Pos.X, again.Parts[^1].Pos.X, 3);
        var vessel = Vessel.FromCraft(again, Catalog);
        Assert.Equal(12, vessel.Parts.Count);
        Assert.True(vessel.MaxStage >= 1);
    }

    [Fact]
    public void Picking_The_Root_Takes_The_Whole_Craft_And_Puts_It_Back()
    {
        var editor = Aurore();
        var count = editor.Parts.Count;
        editor.PickUp(editor.Root!);
        Assert.Empty(editor.Parts);
        var placement = editor.FindPlacement(DVec3.Zero, -DVec3.UnitZ, Front, (0, 0));
        Assert.Null(placement!.Parent);
        Assert.True(editor.Place(placement));
        Assert.Equal(count, editor.Parts.Count);
    }

    [Fact]
    public void Plane_From_The_Hangar_Starts_On_The_Runway_And_Sits_On_Its_Wheels()
    {
        var game = new Apoapsis.Game.Game { Site = LaunchSite.Find("kourou") };
        Assert.True(game.Launch("faucon"));
        var v = game.Vessel;
        var up = v.Position.Normalized();
        Assert.True(Math.Abs(v.Nose.Dot(up)) < 0.05, "le nez doit être à l'horizontale");

        for (var t = 0.0; t < 3.0; t += 1.0 / 50.0)
            game.Update(1.0 / 50.0);
        Assert.False(v.Crashed);
        Assert.True(v.GroundedWheels >= 3, $"seulement {v.GroundedWheels} roues au sol");
        Assert.True(Math.Abs(v.Nose.Dot(up)) < 0.1, "l'avion a basculé");
        Assert.True((v.Velocity - Vessel.SurfaceVelocity(v.RefBody, v.Position)).Length() < 0.5, "l'avion glisse");
    }

    /// <summary>
    /// Symétrie miroir (hangar) : la pièce et son reflet par le plan X = 0, orientation reflétée
    /// (sortie de surface et nez), déplacés en reflet, repris ensemble, gardés dans le plan.
    /// </summary>
    [Fact]
    public void Mirror_Symmetry_Places_A_Reflected_Copy()
    {
        var editor = Aurore();
        var before = editor.Parts.Count;
        editor.Mirror = true;
        editor.Symmetry = 4;   // ignorée tant que le miroir est actif
        editor.Grab("fin_f3");
        editor.RotateHeld(DVec3.UnitZ, 20.0 * Math.PI / 180.0);   // flèche : le reflet doit la refléter

        var dir = new DVec3(-1, 0, -0.5).Normalized();
        var placement = editor.FindPlacement(new DVec3(30, -15, 15), dir, Front, (0, 0))!;
        Assert.Equal(2, placement.Poses.Count);
        Assert.True(placement.IsMirrored(1));
        var (_, pos, rot) = placement.Poses[0];
        var (_, mpos, mrot) = placement.Poses[1];
        Assert.True((mpos - CraftEditor.MirrorPos(pos)).Length() < 1e-9);
        foreach (var axis in new[] { DVec3.UnitX, DVec3.UnitY })
            Assert.True((mrot.Rotate(axis) - CraftEditor.MirrorPos(rot.Rotate(axis))).Length() < 1e-9, $"axe {axis} non reflété");
        Assert.True(CraftEditor.MirrorRot(CraftEditor.MirrorRot(rot)).Rotate(DVec3.UnitZ).Dot(rot.Rotate(DVec3.UnitZ)) > 0.999999);

        Assert.True(editor.Place(placement));
        Assert.Equal(before + 2, editor.Parts.Count);
        var pair = editor.Parts.Where(p => p.PartId == "fin_f3").TakeLast(2).ToList();
        Assert.True(editor.IsMirrorGroup(pair[0]));
        Assert.Single(pair, p => p.Mirror);

        // Déplacer l'un : l'autre suit en reflet (même hauteur, côté opposé).
        editor.MoveGroup(pair[0], new DVec3(0.3, 0.5, 0.2));
        Assert.True((pair[1].Pos - CraftEditor.MirrorPos(pair[0].Pos)).Length() < 1e-9);
        editor.RotateGroup(pair[0], DVec3.UnitX, 0.3);
        Assert.True((pair[1].Pos - CraftEditor.MirrorPos(pair[0].Pos)).Length() < 1e-9);
        foreach (var axis in new[] { DVec3.UnitX, DVec3.UnitY })
            Assert.True((pair[1].Rot.Rotate(axis) - CraftEditor.MirrorPos(pair[0].Rot.Rotate(axis))).Length() < 1e-9);

        // Le plan relu garde la paire miroir.
        var back = new CraftEditor(Catalog);
        back.Load(Craft.Parse(editor.ToCraft().ToJson())!);
        Assert.Single(back.Parts, p => p.Mirror);

        // Reprendre le reflet : la paire part, le miroir revient, et la pose suivante refait le reflet.
        editor.Mirror = false;
        editor.PickUp(pair.First(p => p.Mirror));
        Assert.Equal(before, editor.Parts.Count);
        Assert.True(editor.Mirror);
        Assert.False(editor.Held!.Mirror);

        // Sur le plan (rayon dans le plan X = 0) : une seule pose.
        var onPlane = editor.FindPlacement(new DVec3(0, -15, 30), -DVec3.UnitZ, Front, (0, 0))!;
        Assert.Single(onPlane.Poses);
    }
}
