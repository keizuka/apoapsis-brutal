using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>Pièce posée dans l'éditeur : position et rotation dans le repère du plan (+Y = nez).</summary>
public sealed class EditorPart(Part template)
{
    public Part Template { get; } = template;
    public string PartId => Template.Id;
    public DVec3 Pos;
    public DQuat Rot = DQuat.Identity;
    public EditorPart? Parent;
    public readonly List<EditorPart> Children = [];
    public int Stage = -1;
    public int Sym = -1;

    /// <summary>Reflet de l'autre pièce de son groupe miroir (plan X = 0 du vaisseau).</summary>
    public bool Mirror;

    public double HalfHeight => Template.Height * 0.5;

    /// <summary>Distance du centre de la pièce à sa face d'attache radiale (selon son +X).</summary>
    public double RadialOffset => Template.Shape is "box" or "wing" ? Template.SizeX * 0.5 : Template.MaxRadius;

    public IEnumerable<EditorPart> Subtree()
    {
        yield return this;
        foreach (var c in Children)
            foreach (var d in c.Subtree())
                yield return d;
    }
}

/// <summary>Point d'attache libre : position et direction sortante (repère du plan).</summary>
public readonly record struct AttachNode(EditorPart Owner, DVec3 Pos, DVec3 Dir, bool Side);

/// <summary>
/// Où poser la pièce tenue : une pose par copie de symétrie. <paramref name="Mirrored"/> : la
/// pose de même rang est le reflet de la première (symétrie miroir), sous-arbre compris.
/// </summary>
public sealed record Placement(EditorPart? Parent, List<(EditorPart Parent, DVec3 Pos, DQuat Rot)> Poses, bool Radial,
    bool[]? Mirrored = null)
{
    public bool IsMirrored(int k) => Mirrored is { } m && k < m.Length && m[k];
}

/// <summary>
/// Éditeur de vaisseau (VAB pour les fusées, hangar pour les avions) : arbre de
/// pièces posées, points d'attache en pile (haut/bas de chaque pièce cylindrique
/// et face extérieure des pièces radiales), attache en surface des pièces
/// radiales avec symétrie 1 à 8 autour de l'axe du parent, prise d'une pièce et
/// de son sous-arbre (et de ses copies symétriques), étagement automatique.
/// Le repère du plan est celui du format 2 du jeu Godot : +Y = nez, sommet de la
/// racine en Y = 0, pièce radiale dont le +X sort de la surface.
/// </summary>
public sealed class CraftEditor
{
    private readonly PartCatalog _catalog;
    private int _nextSym;

    public CraftEditor(PartCatalog catalog) => _catalog = catalog;

    public string Name = "Nouveau vaisseau";
    public string Description = "";

    /// <summary>« » (VAB, fusée) ou « hangar » (avion : posé en bout de piste au lancement).</summary>
    public string Mode = "";

    public EditorPart? Root { get; private set; }
    public List<EditorPart> Parts { get; } = [];

    /// <summary>Pièce (et sous-arbre) tenue au curseur, positions relatives à sa racine.</summary>
    public EditorPart? Held { get; private set; }

    /// <summary>Symétrie des poses radiales (1, 2, 3, 4, 6 ou 8).</summary>
    public int Symmetry = 1;

    public static readonly int[] SymmetryChoices = [1, 2, 3, 4, 6, 8];

    /// <summary>
    /// Symétrie miroir (R) : une pièce radiale et son reflet par le plan X = 0 du vaisseau
    /// (plan qui contient l'axe et le dessus : ailes gauche et droite d'un avion). Remplace la
    /// symétrie radiale tant qu'elle est active.
    /// </summary>
    public bool Mirror;

    /// <summary>Reflet d'un point par le plan X = 0.</summary>
    public static DVec3 MirrorPos(DVec3 p) => new(-p.X, p.Y, p.Z);

    /// <summary>
    /// Orientation du reflet d'une pièce : M·R·M_Z (M reflet du plan X = 0, M_Z celui du plan
    /// local XY de la pièce), une vraie rotation. Le +X de la pièce (sortie de surface) et son
    /// +Y (nez) sont reflétés ; son dessus (+Z) passe dessous, ce qui ne change rien aux pièces
    /// symétriques dessus-dessous (ailes, ailerons, gouvernes). Involution : deux reflets = rien.
    /// </summary>
    public static DQuat MirrorRot(DQuat q) =>
        (new DQuat(q.W, q.X, -q.Y, -q.Z) * DQuat.FromAxisAngle(DVec3.UnitY, Math.PI)).Normalized();

    /// <summary>Pièce, position et orientation de chaque morceau de la pièce tenue à la pose <paramref name="k"/>.</summary>
    public IEnumerable<(EditorPart Part, DVec3 Pos, DQuat Rot)> GhostParts(Placement placement, int k)
    {
        if (Held is not { } held)
            yield break;
        var (_, pos, rot) = placement.Poses[k];
        var mirrored = placement.IsMirrored(k);
        if (mirrored)
            (pos, rot) = (MirrorPos(pos), MirrorRot(rot));
        var inv = held.Rot.Conjugate();
        foreach (var p in held.Subtree())
        {
            var (at, turn) = (pos + rot.Rotate(inv.Rotate(p.Pos - held.Pos)), rot * inv * p.Rot);
            yield return mirrored ? (p, MirrorPos(at), MirrorRot(turn)) : (p, at, turn);
        }
    }

    /// <summary>Reflète un sous-arbre posé (chaque pièce séparément) par le plan X = 0.</summary>
    private static void Reflect(EditorPart root)
    {
        foreach (var p in root.Subtree())
        {
            p.Pos = MirrorPos(p.Pos);
            p.Rot = MirrorRot(p.Rot);
            p.Mirror = !p.Mirror;
        }
    }

    /// <summary>Groupe de deux pièces reflets l'une de l'autre.</summary>
    public bool IsMirrorGroup(EditorPart part) => part.Sym >= 0 && Group(part) is { Count: 2 } g && g[0].Mirror != g[1].Mirror;

    /// <summary>
    /// Porteuse du reflet : la pièce de même modèle à la place reflétée de <paramref name="parent"/>
    /// (l'autre aile), elle-même si elle est sur le plan (le fuselage).
    /// </summary>
    private EditorPart MirrorParent(EditorPart parent)
    {
        var target = MirrorPos(parent.Pos);
        return Parts.Where(q => q.PartId == parent.PartId && (q.Pos - target).LengthSquared() < 0.05 * 0.05)
            .OrderBy(q => q == parent ? 0 : 1).FirstOrDefault() ?? parent;
    }

    /// <summary>
    /// Aimantation (C) : poses radiales par pas de 15° autour de l'axe du parent, outils
    /// par pas de 0,1 m et de 15°. Coupée, la pièce suit exactement le curseur.
    /// </summary>
    public bool Snap = true;

    public const double SnapAngle = 15.0 * Math.PI / 180.0;

    /// <summary>
    /// Rotation propre de la pièce tenue, dans son repère, appliquée par-dessus la pose
    /// (pile, surface ou racine) : tangage, lacet et roulis choisis au clavier.
    /// </summary>
    public DQuat HeldRotation = DQuat.Identity;

    /// <summary>Tourne la pièce tenue autour d'un de ses axes locaux (X tangage, Z lacet, Y roulis).</summary>
    public void RotateHeld(DVec3 localAxis, double angle) =>
        HeldRotation = (HeldRotation * DQuat.FromAxisAngle(localAxis, angle)).Normalized();

    /// <summary>Incrémenté à chaque modification (pour recalculer le bilan à la demande).</summary>
    public int Revision { get; private set; }

    // ------------------------------------------------------------ historique

    private const int HistoryDepth = 100;
    private readonly List<Craft> _undo = [];
    private readonly List<Craft> _redo = [];

    /// <summary>La pièce tenue a été reprise sur le vaisseau (l'état d'avant est déjà dans l'historique).</summary>
    private bool _heldFromCraft;

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    /// <summary>Mémorise l'état courant avant une modification (Ctrl+Z y reviendra).</summary>
    public void Checkpoint()
    {
        _undo.Add(ToCraft());
        if (_undo.Count > HistoryDepth)
            _undo.RemoveAt(0);
        _redo.Clear();
    }

    /// <summary>
    /// Revient à l'état précédent. Une pièce reprise et encore en main retourne à sa
    /// place ; une pièce neuve en main est simplement lâchée.
    /// </summary>
    public bool Undo()
    {
        if (Held is not null && !_heldFromCraft)
        {
            DropHeld();
            return true;
        }
        if (_undo.Count == 0)
            return false;
        if (Held is null)
            _redo.Add(ToCraft());
        Restore(_undo[^1]);
        _undo.RemoveAt(_undo.Count - 1);
        return true;
    }

    public bool Redo()
    {
        if (_redo.Count == 0)
            return false;
        _undo.Add(ToCraft());
        Restore(_redo[^1]);
        _redo.RemoveAt(_redo.Count - 1);
        return true;
    }

    /// <summary>Recharge un état de l'historique sans toucher au nom ni au bâtiment en cours.</summary>
    private void Restore(Craft state)
    {
        var (name, description, mode, symmetry, manual) = (Name, Description, Mode, Symmetry, ManualStaging);
        Load(state);
        (Name, Description, Mode, Symmetry, ManualStaging) = (name, description, mode, symmetry, manual);
    }

    // ------------------------------------------------------------------ plans

    public void Clear()
    {
        Parts.Clear();
        Root = null;
        Held = null;
        _heldFromCraft = false;
        ManualStaging = false;
        Revision++;
    }

    /// <summary>Train sorti au lancement (repris du plan chargé).</summary>
    public bool GearDown { get; set; } = true;

    public void Load(Craft craft)
    {
        _catalog.Embed(new System.Text.Json.Nodes.JsonArray([.. craft.CustomParts.Select(c => (System.Text.Json.Nodes.JsonNode)c.DeepClone())]));
        Clear();
        Name = craft.Name;
        Description = craft.Description;
        Mode = craft.Editor;
        GearDown = craft.GearDown;
        var made = new List<EditorPart?>();
        foreach (var cp in craft.Parts)
        {
            if (_catalog.Template(cp.PartId) is not { } template)
            {
                made.Add(null);
                continue;
            }
            var e = new EditorPart(template.Clone()) { Pos = cp.Pos, Rot = cp.Rot, Stage = cp.Stage, Sym = cp.Sym, Mirror = cp.Mirror };
            foreach (var (key, value) in cp.Settings)
                Tweaks.Set(e.Template, key, value);
            if (cp.Fuel is { } fuel && e.Template.Module<TankModule>() is { } tank)
                tank.Amount = Math.Clamp(fuel, 0.0, tank.Capacity);
            made.Add(e);
            Parts.Add(e);
        }
        for (var i = 0; i < craft.Parts.Count; i++)
        {
            if (made[i] is not { } e)
                continue;
            var parent = craft.Parts[i].Parent;
            if (parent >= 0 && parent < made.Count && made[parent] is { } p)
            {
                e.Parent = p;
                p.Children.Add(e);
            }
            else
                Root ??= e;
        }
        _nextSym = Parts.Count == 0 ? 0 : Parts.Max(p => p.Sym) + 1;
        if (Parts.All(p => p.Stage < 0))
            AutoStage(); // plan sans étagement : on le calcule comme au lancement
        Revision++;
    }

    /// <summary>Plan au format 2 : parcours en profondeur depuis la racine (le parent précède l'enfant).</summary>
    public Craft ToCraft()
    {
        var craft = new Craft { Name = Name, Description = Description, Editor = Mode, Id = Craft.Slug(Name), GearDown = GearDown };
        if (Root is null)
            return craft;
        var order = Root.Subtree().ToList();
        var index = order.Select((p, i) => (p, i)).ToDictionary(t => t.p, t => t.i);
        foreach (var p in order)
        {
            craft.Parts.Add(new CraftPart
            {
                PartId = p.PartId,
                Pos = p.Pos,
                Rot = p.Rot,
                Parent = p.Parent is { } parent ? index[parent] : -1,
                Stage = p.Stage,
                Sym = p.Sym,
                Mirror = p.Mirror,
                Settings = Tweaks.Snapshot(p.Template),
                Fuel = p.Template.Module<TankModule>() is { } t && t.Amount < t.Capacity - 1e-6 ? t.Amount : null,
            });
        }
        if (PartCatalog.Embedded(order.Select(p => p.Template)) is { } defs)
            craft.CustomParts = [.. defs.OfType<System.Text.Json.Nodes.JsonObject>().Select(d => (System.Text.Json.Nodes.JsonObject)d.DeepClone())];
        return craft;
    }

    /// <summary>
    /// L'étagement a été retouché à la main : les poses suivantes ne le recalculent plus,
    /// elles rangent seulement les nouvelles pièces (jusqu'au bouton « Étagement automatique »).
    /// </summary>
    public bool ManualStaging;

    /// <summary>Étagement automatique (comme le jeu Godot) recopié sur les pièces posées.</summary>
    public void AutoStage()
    {
        ManualStaging = false;
        ApplyAutoStages(onlyNew: false);
    }

    private void ApplyAutoStages(bool onlyNew)
    {
        if (Root is null)
            return;
        var order = Root.Subtree().ToList();
        var craft = ToCraft();
        foreach (var cp in craft.Parts)
            cp.Stage = -1;
        var v = Vessel.FromCraft(craft, _catalog);
        StageStats.AutoStage(v.Parts);
        var last = Parts.Count == 0 ? -1 : Parts.Max(p => p.Stage);
        for (var i = 0; i < order.Count && i < v.Parts.Count; i++)
        {
            if (!onlyNew)
                order[i].Stage = v.Parts[i].Stage;
            else if (order[i].Stage < 0 && v.Parts[i].Stage >= 0)
                order[i].Stage = Math.Min(v.Parts[i].Stage, Math.Max(last, 0)); // dans les étages existants
        }
    }

    // ------------------------------------------------------------- étages à la main

    /// <summary>Numéros d'étage utilisés, du premier allumé (le plus grand) au dernier.</summary>
    public List<int> StageNumbers() => Parts.Where(p => p.Stage >= 0).Select(p => p.Stage).Distinct().OrderDescending().ToList();

    /// <summary>
    /// Range des pièces dans l'étage <paramref name="stage"/>. Un numéro au-dessus du plus grand
    /// crée un étage allumé en premier ; −1 en crée un allumé en dernier (les autres montent d'un cran).
    /// </summary>
    public void SetStage(IEnumerable<EditorPart> parts, int stage)
    {
        var moved = parts.ToList();
        if (stage < 0)
        {
            foreach (var p in Parts.Where(p => p.Stage >= 0))
                p.Stage++;
            stage = 0;
        }
        foreach (var p in moved)
            p.Stage = stage;
        CompactStages();
        ManualStaging = true;
        Revision++;
    }

    /// <summary>Échange deux étages (ordre d'allumage).</summary>
    public void SwapStages(int a, int b)
    {
        foreach (var p in Parts)
            p.Stage = p.Stage == a ? b : p.Stage == b ? a : p.Stage;
        ManualStaging = true;
        Revision++;
    }

    /// <summary>Renumérote les étages sans trou (0 = dernier allumé), dans le même ordre.</summary>
    private void CompactStages()
    {
        var map = Parts.Where(p => p.Stage >= 0).Select(p => p.Stage).Distinct().Order()
            .Select((stage, i) => (stage, i)).ToDictionary(t => t.stage, t => t.i);
        foreach (var p in Parts.Where(p => p.Stage >= 0))
            p.Stage = map[p.Stage];
    }

    /// <summary>Vaisseau d'aperçu (bilan Δv/TWR), null si le plan est vide.</summary>
    public Vessel? Preview() => Root is null ? null : Vessel.FromCraft(ToCraft(), _catalog);

    // ------------------------------------------------------------- prise et pose

    /// <summary>Prend une pièce neuve du catalogue au curseur.</summary>
    public void Grab(string partId)
    {
        if (_catalog.Template(partId) is not { } template)
            return;
        Held = new EditorPart(template.Clone());
        HeldRotation = DQuat.Identity;
        _heldFromCraft = false;
    }

    /// <summary>
    /// Prend en main une copie d'une pièce posée et de tout ce qui y est accroché (Alt+clic,
    /// comme KSP) : mêmes réglages, même rotation ; la symétrie prend le nombre de ses copies.
    /// </summary>
    public void Duplicate(EditorPart part)
    {
        var copy = CloneSubtree(part);
        var remap = new Dictionary<int, int>();
        foreach (var p in copy.Subtree().Skip(1))
            if (p.Sym >= 0)
                p.Sym = remap.TryGetValue(p.Sym, out var id) ? id : remap[p.Sym] = _nextSym++;
        copy.Sym = -1;
        copy.Stage = -1;
        HeldRotation = part.Parent is { } carrier && !part.Template.Radial
            ? (carrier.Rot.Conjugate() * part.Rot).Normalized()
            : DQuat.Identity;
        if (part.Sym >= 0)
        {
            Mirror = IsMirrorGroup(part);
            if (!Mirror)
                Symmetry = Math.Clamp(Group(part).Count, 1, 8);
        }
        // Le reflet est repris tel qu'il apparaît : on tient l'original, il sera reflété à la pose.
        if (part.Mirror)
            Reflect(copy);
        MakeRelative(copy);
        Held = copy;
        _heldFromCraft = false;
    }

    public void DropHeld()
    {
        Held = null;
        _heldFromCraft = false;
    }

    /// <summary>
    /// Prend une pièce posée avec son sous-arbre ; ses copies symétriques disparaissent
    /// (la symétrie courante prend leur nombre). La racine emporte tout le vaisseau.
    /// </summary>
    public void PickUp(EditorPart part)
    {
        Checkpoint();
        _heldFromCraft = true;
        // Pièce en pile : elle garde sa rotation par rapport à sa porteuse.
        HeldRotation = part.Parent is { } carrier && !part.Template.Radial
            ? (carrier.Rot.Conjugate() * part.Rot).Normalized()
            : part == Root ? part.Rot : DQuat.Identity;
        if (part == Root)
        {
            Held = Root;
            Root = null;
            Parts.Clear();
            MakeRelative(Held);
            Revision++;
            return;
        }

        if (part.Sym >= 0)
        {
            Mirror = IsMirrorGroup(part);
            var siblings = Parts.Where(p => p.Sym == part.Sym && p != part).ToList();
            if (!Mirror)
                Symmetry = Math.Clamp(siblings.Count + 1, 1, 8);
            foreach (var s in siblings)
                Detach(s);
        }
        Detach(part);
        // Reflet repris : on tient l'original (son reflet est refait à la pose).
        if (part.Mirror)
            Reflect(part);
        Held = part;
        MakeRelative(part);
        Revision++;
    }

    private void Detach(EditorPart part)
    {
        part.Parent?.Children.Remove(part);
        part.Parent = null;
        foreach (var p in part.Subtree().ToList())
            Parts.Remove(p);
    }

    /// <summary>Exprime le sous-arbre tenu relativement à sa racine (posée ensuite n'importe où).</summary>
    private static void MakeRelative(EditorPart held)
    {
        var inv = held.Rot.Conjugate();
        foreach (var p in held.Subtree().Skip(1))
        {
            p.Pos = inv.Rotate(p.Pos - held.Pos);
            p.Rot = inv * p.Rot;
        }
        held.Pos = DVec3.Zero;
        held.Rot = DQuat.Identity;
    }

    /// <summary>Pose la pièce tenue (et ses copies symétriques). Sans parent : elle devient la racine.</summary>
    public bool Place(Placement placement)
    {
        if (Held is not { } held)
            return false;
        if (placement.Parent is null && Root is not null)
            return false;

        // Une pièce reprise a déjà son point de retour (pris à la reprise).
        if (!_heldFromCraft)
            Checkpoint();
        _heldFromCraft = false;

        var sym = placement.Poses.Count > 1 ? _nextSym++ : -1;
        for (var k = 0; k < placement.Poses.Count; k++)
        {
            var (parent, pos, rot) = placement.Poses[k];
            var copy = k == 0 ? held : CloneSubtree(held);
            if (placement.IsMirrored(k))
            {
                Transform(copy, MirrorPos(pos), MirrorRot(rot));
                Reflect(copy);
            }
            else
                Transform(copy, pos, rot);
            if (sym >= 0)
                copy.Sym = sym;
            if (placement.Parent is null)
            {
                Root = copy;
            }
            else
            {
                copy.Parent = parent;
                parent.Children.Add(copy);
            }
            Parts.AddRange(copy.Subtree());
        }

        Held = null;
        if (ManualStaging)
            ApplyAutoStages(onlyNew: true);
        else
            AutoStage();
        Revision++;
        return true;
    }

    /// <summary>Place un sous-arbre exprimé relativement à sa racine en (<paramref name="pos"/>, <paramref name="rot"/>).</summary>
    private static void Transform(EditorPart root, DVec3 pos, DQuat rot)
    {
        foreach (var p in root.Subtree().Skip(1))
        {
            p.Pos = pos + rot.Rotate(p.Pos);
            p.Rot = rot * p.Rot;
        }
        root.Pos = pos;
        root.Rot = rot;
    }

    private static EditorPart CloneSubtree(EditorPart source)
    {
        var copy = new EditorPart(source.Template.Clone()) { Pos = source.Pos, Rot = source.Rot, Stage = source.Stage, Sym = source.Sym, Mirror = source.Mirror };
        foreach (var child in source.Children)
        {
            var c = CloneSubtree(child);
            c.Parent = copy;
            copy.Children.Add(c);
        }
        return copy;
    }

    // ------------------------------------------------------- outils déplacer / tourner

    /// <summary>Une pièce posée et ses copies symétriques.</summary>
    public List<EditorPart> Group(EditorPart part) =>
        part.Sym >= 0 ? Parts.Where(p => p.Sym == part.Sym && p.PartId == part.PartId).ToList() : [part];

    /// <summary>Pivot d'une pièce : son point d'attache si elle est radiale, son centre sinon.</summary>
    public static DVec3 AttachPoint(EditorPart part) =>
        part.Template.Radial ? part.Pos - part.Rot.Rotate(DVec3.UnitX) * part.RadialOffset : part.Pos;

    /// <summary>
    /// Décale une pièce posée (avec ce qui y est accroché) de <paramref name="delta"/>
    /// (repère du plan) ; ses copies symétriques suivent, chacune dans son propre sens.
    /// </summary>
    public void MoveGroup(EditorPart part, DVec3 delta)
    {
        var inv = part.Rot.Conjugate();
        var mirror = IsMirrorGroup(part);
        foreach (var member in Group(part))
        {
            // Groupe miroir : le reflet bouge en reflet (MirrorPos est linéaire).
            var d = mirror ? (member == part ? delta : MirrorPos(delta)) : (member.Rot * inv).Rotate(delta);
            foreach (var p in member.Subtree())
                p.Pos += d;
        }
        Revision++;
    }

    /// <summary>
    /// Tourne une pièce posée (avec ce qui y est accroché) autour d'un de ses axes
    /// locaux ; ses copies symétriques tournent de la même façon dans leur repère.
    /// </summary>
    public void RotateGroup(EditorPart part, DVec3 localAxis, double angle)
    {
        var mirror = IsMirrorGroup(part);
        var axis = part.Rot.Rotate(localAxis);
        foreach (var member in Group(part))
        {
            // Groupe miroir : reflet de la rotation, axe −M·a même angle.
            var turn = !mirror ? DQuat.FromAxisAngle(member.Rot.Rotate(localAxis), angle)
                : member == part ? DQuat.FromAxisAngle(axis, angle) : DQuat.FromAxisAngle(-MirrorPos(axis), angle);
            var pivot = AttachPoint(member);
            foreach (var p in member.Subtree())
            {
                p.Pos = pivot + turn.Rotate(p.Pos - pivot);
                p.Rot = (turn * p.Rot).Normalized();
            }
        }
        Revision++;
    }

    // ------------------------------------------------------------- attaches

    /// <summary>Points d'attache libres : haut et bas des pièces en pile, face extérieure des radiales.</summary>
    public List<AttachNode> FreeNodes()
    {
        var nodes = new List<AttachNode>();
        foreach (var p in Parts)
        {
            if (p.Template.Radial)
            {
                // Face extérieure : on y accroche un booster, un réservoir…
                if (p.Children.Any(c => !c.Template.Radial))
                    continue;
                var dir = p.Rot.Rotate(DVec3.UnitX);
                nodes.Add(new AttachNode(p, p.Pos + dir * p.RadialOffset, dir, Side: true));
                continue;
            }
            var axis = p.Rot.Rotate(DVec3.UnitY);
            foreach (var sign in new[] { 1.0, -1.0 })
            {
                var pos = p.Pos + axis * (sign * p.HalfHeight);
                if (!Occupied(p, pos))
                    nodes.Add(new AttachNode(p, pos, axis * sign, Side: false));
            }
        }
        return nodes;
    }

    /// <summary>Un nœud est pris si une autre pièce en pile a l'un de ses propres nœuds au même endroit.</summary>
    private bool Occupied(EditorPart owner, DVec3 node)
    {
        foreach (var q in Parts)
        {
            if (q == owner || q.Template.Radial)
                continue;
            var axis = q.Rot.Rotate(DVec3.UnitY);
            if ((q.Pos + axis * q.HalfHeight - node).LengthSquared() < 0.02 || (q.Pos - axis * q.HalfHeight - node).LengthSquared() < 0.02)
                return true;
        }
        return false;
    }

    /// <summary>
    /// Pose proposée pour la pièce tenue sous le rayon (repère du plan) : nœud de pile le
    /// plus proche du curseur à l'écran (<paramref name="toScreen"/>, moins de
    /// <paramref name="snapPixels"/>), ou surface d'une pièce pour une pièce radiale.
    /// Plan vide : la pièce devient la racine, sommet en Y = 0.
    /// </summary>
    public Placement? FindPlacement(DVec3 rayOrigin, DVec3 rayDir, Func<DVec3, (double X, double Y)?> toScreen,
        (double X, double Y) cursor, double snapPixels = 40.0)
    {
        if (Held is not { } held)
            return null;

        if (Root is null)
        {
            // Sommet de la pièce tournée en Y = 0.
            var top = Math.Abs(HeldRotation.Rotate(DVec3.UnitY).Y) * held.HalfHeight;
            return new Placement(null, [(null!, new DVec3(0.0, -top, 0.0), HeldRotation)], false);
        }

        if (held.Template.Radial)
            return SurfacePlacement(held, rayOrigin, rayDir);

        // Nœuds de pile : le plus proche du curseur.
        AttachNode? best = null;
        var bestDistance = snapPixels;
        foreach (var node in FreeNodes())
        {
            if (toScreen(node.Pos) is not { } screen)
                continue;
            var d = Math.Sqrt((screen.X - cursor.X) * (screen.X - cursor.X) + (screen.Y - cursor.Y) * (screen.Y - cursor.Y));
            if (d < bestDistance)
                (best, bestDistance) = (node, d);
        }
        if (best is not { } n)
            return null;

        if (n.Side)
        {
            // Sur la face d'une pièce radiale : axes parallèles, flanc contre la face ; symétrie du groupe.
            var group = n.Owner.Sym >= 0 ? Parts.Where(p => p.Sym == n.Owner.Sym).ToList() : [n.Owner];
            if (IsMirrorGroup(n.Owner))
            {
                // Paire miroir : pose sur l'original, puis son reflet sur l'autre.
                var original = group.First(o => !o.Mirror);
                var at = original.Pos + original.Rot.Rotate(DVec3.UnitX) * (original.RadialOffset + held.Template.MaxRadius);
                var turn = original.Rot * HeldRotation;
                return new Placement(n.Owner, [(original, at, turn), (group.First(o => o.Mirror), MirrorPos(at), MirrorRot(turn))],
                    false, [false, true]);
            }
            var poses = group.Select(owner =>
            {
                var dir = owner.Rot.Rotate(DVec3.UnitX);
                return (owner, owner.Pos + dir * (owner.RadialOffset + held.Template.MaxRadius), owner.Rot * HeldRotation);
            }).ToList();
            return new Placement(n.Owner, poses, false);
        }

        // En pile : orientation de la pièce porteuse (plus la rotation choisie), le nœud de la
        // pièce tenue le plus tourné vers la porteuse posé sur le nœud libre.
        var rot = n.Owner.Rot * HeldRotation;
        var axis = rot.Rotate(DVec3.UnitY);
        var center = n.Pos + axis * (axis.Dot(n.Dir) < 0.0 ? -held.HalfHeight : held.HalfHeight);
        return new Placement(n.Owner, [(n.Owner, center, rot)], false);
    }

    private Placement? SurfacePlacement(EditorPart held, DVec3 rayOrigin, DVec3 rayDir)
    {
        if (Raycast(rayOrigin, rayDir, exclude: null) is not { } hit)
            return null;
        var parent = hit.Part;
        var local = hit.LocalPoint;
        var normal = hit.LocalNormal;

        // Aimantation : flanc d'une pièce ronde, angle autour de son axe arrondi à 15°.
        if (Snap && parent.Template.Shape is not ("box" or "wing") && Math.Abs(normal.Y) < 1e-6)
        {
            var angle = Math.Atan2(-local.Z, local.X);
            var snapped = DQuat.FromAxisAngle(DVec3.UnitY, Math.Round(angle / SnapAngle) * SnapAngle - angle);
            (local, normal) = (snapped.Rotate(local), snapped.Rotate(normal));
        }

        var poses = new List<(EditorPart, DVec3, DQuat)>();
        var n = Mirror ? 1 : Math.Max(Symmetry, 1);
        for (var k = 0; k < n; k++)
        {
            // Copies réparties autour de l'axe Y du parent.
            var turn = DQuat.FromAxisAngle(DVec3.UnitY, 2.0 * Math.PI * k / n);
            var p = turn.Rotate(local);
            var outward = turn.Rotate(normal);
            var rotLocal = RadialRotation(outward) * HeldRotation;
            // Pivot au point d'attache : la face (-X de la pièce tournée) reste sur le point visé.
            var center = p + rotLocal.Rotate(DVec3.UnitX) * held.RadialOffset;
            poses.Add((parent, parent.Pos + parent.Rot.Rotate(center), parent.Rot * rotLocal));
        }
        if (Mirror)
        {
            var (_, pos, rot) = poses[0];
            // Sur le plan (dessus d'un fuselage) : pas de reflet, il tomberait sur la pièce même.
            if (Math.Abs(pos.X) > 0.02)
            {
                poses.Add((MirrorParent(parent), MirrorPos(pos), MirrorRot(rot)));
                return new Placement(parent, poses, true, [false, true]);
            }
        }
        return new Placement(parent, poses, true);
    }

    /// <summary>
    /// Rotation d'une pièce radiale dont le +X sort selon <paramref name="outward"/> : un
    /// lacet autour de Y (son +Y reste vers le nez, comme les plans du jeu Godot), puis
    /// l'inclinaison s'il le faut (surface non verticale).
    /// </summary>
    public static DQuat RadialRotation(DVec3 outward)
    {
        var horizontal = new DVec3(outward.X, 0.0, outward.Z);
        if (horizontal.LengthSquared() < 1e-8)
            return DQuat.FromTo(DVec3.UnitX, outward);
        var yaw = DQuat.FromAxisAngle(DVec3.UnitY, Math.Atan2(-horizontal.Z, horizontal.X));
        return DQuat.FromTo(yaw.Rotate(DVec3.UnitX), outward) * yaw;
    }

    /// <summary>Rayon (repère du plan) contre les pièces : la plus proche touchée, point et normale locaux.</summary>
    public (EditorPart Part, double T, DVec3 LocalPoint, DVec3 LocalNormal)? Raycast(DVec3 origin, DVec3 dir, EditorPart? exclude)
    {
        (EditorPart Part, double T, DVec3 LocalPoint, DVec3 LocalNormal)? best = null;
        foreach (var p in Parts)
        {
            if (p == exclude)
                continue;
            var inv = p.Rot.Conjugate();
            var o = inv.Rotate(origin - p.Pos);
            var d = inv.Rotate(dir);
            var hit = p.Template.Shape is "box" or "wing"
                ? RayBox(o, d, new DVec3(p.Template.SizeX * 0.5, p.Template.SizeY * 0.5, Math.Max(p.Template.SizeZ * 0.5, 0.08)))
                : RayCylinder(o, d, p.Template.MaxRadius, p.HalfHeight);
            if (hit is { } h && (best is null || h.T < best.Value.T))
                best = (p, h.T, o + d * h.T, h.Normal);
        }
        return best;
    }

    private static (double T, DVec3 Normal)? RayCylinder(DVec3 o, DVec3 d, double r, double h)
    {
        (double T, DVec3 N)? best = null;
        var a = d.X * d.X + d.Z * d.Z;
        if (a > 1e-12)
        {
            var b = 2.0 * (o.X * d.X + o.Z * d.Z);
            var c = o.X * o.X + o.Z * o.Z - r * r;
            var disc = b * b - 4.0 * a * c;
            if (disc >= 0.0)
            {
                var t = (-b - Math.Sqrt(disc)) / (2.0 * a);
                var y = o.Y + d.Y * t;
                if (t > 0.0 && Math.Abs(y) <= h)
                {
                    var p = o + d * t;
                    best = (t, new DVec3(p.X, 0.0, p.Z).Normalized());
                }
            }
        }
        if (Math.Abs(d.Y) > 1e-12)
        {
            foreach (var sign in new[] { 1.0, -1.0 })
            {
                var t = (sign * h - o.Y) / d.Y;
                var p = o + d * t;
                if (t > 0.0 && p.X * p.X + p.Z * p.Z <= r * r && (best is null || t < best.Value.T))
                {
                    // Sur un fond, la normale « radiale » est celle du bord le plus proche.
                    var radial = new DVec3(p.X, 0.0, p.Z);
                    best = (t, radial.LengthSquared() > 1e-6 ? radial.Normalized() : DVec3.UnitX);
                }
            }
        }
        return best;
    }

    private static (double T, DVec3 Normal)? RayBox(DVec3 o, DVec3 d, DVec3 half)
    {
        double tMin = double.NegativeInfinity, tMax = double.PositiveInfinity;
        var normal = DVec3.Zero;
        for (var axis = 0; axis < 3; axis++)
        {
            var oa = axis == 0 ? o.X : axis == 1 ? o.Y : o.Z;
            var da = axis == 0 ? d.X : axis == 1 ? d.Y : d.Z;
            var ha = axis == 0 ? half.X : axis == 1 ? half.Y : half.Z;
            if (Math.Abs(da) < 1e-12)
            {
                if (Math.Abs(oa) > ha)
                    return null;
                continue;
            }
            var t1 = (-ha - oa) / da;
            var t2 = (ha - oa) / da;
            var n = axis == 0 ? DVec3.UnitX : axis == 1 ? DVec3.UnitY : DVec3.UnitZ;
            var entryNormal = t1 < t2 ? -n : n;
            if (t1 > t2)
                (t1, t2) = (t2, t1);
            if (t1 > tMin)
                (tMin, normal) = (t1, entryNormal);
            tMax = Math.Min(tMax, t2);
            if (tMin > tMax)
                return null;
        }
        return tMin > 0.0 ? (tMin, normal) : null;
    }

    // ------------------------------------------------------------------ coiffes

    private int _shapedRevision = -1;

    /// <summary>Recalcule la forme des coiffes posées (tout ce qui est au-dessus de chaque base).</summary>
    public void ShapeFairings()
    {
        if (_shapedRevision == Revision)
            return;
        _shapedRevision = Revision;
        foreach (var b in Parts)
        {
            if (b.Template.Module<FairingModule>() is not { } f)
                continue;
            var inv = b.Rot.Conjugate();
            var payload = new List<(DVec3 Pos, DQuat Rot, Part Template)>();
            foreach (var q in Parts)
            {
                if (q == b)
                    continue;
                var local = inv.Rotate(q.Pos - b.Pos);
                if (local.Y <= b.HalfHeight - 0.01 || new DVec3(local.X, 0.0, local.Z).Length() > b.Template.RadiusTop * 4.0 + 1.0)
                    continue;
                payload.Add((local, inv * q.Rot, q.Template));
            }
            f.Shape(b.Template, payload);
        }
    }

    // ------------------------------------------------------------------ bilan

    /// <summary>Boîte englobante approchée du plan (repère du plan) : bas et haut en Y, rayon horizontal.</summary>
    public (double MinY, double MaxY, double Radius, DVec3 Center) Bounds()
    {
        if (Parts.Count == 0)
            return (0.0, 0.0, 0.0, DVec3.Zero);
        double minY = double.PositiveInfinity, maxY = double.NegativeInfinity, radius = 0.0;
        var min = new DVec3(double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity);
        var max = -min;
        foreach (var p in Parts)
        {
            var e = Math.Max(p.Template.MaxRadius, p.HalfHeight);
            minY = Math.Min(minY, p.Pos.Y - e);
            maxY = Math.Max(maxY, p.Pos.Y + e);
            radius = Math.Max(radius, Math.Sqrt(p.Pos.X * p.Pos.X + p.Pos.Z * p.Pos.Z) + e);
            min = new DVec3(Math.Min(min.X, p.Pos.X - e), Math.Min(min.Y, p.Pos.Y - e), Math.Min(min.Z, p.Pos.Z - e));
            max = new DVec3(Math.Max(max.X, p.Pos.X + e), Math.Max(max.Y, p.Pos.Y + e), Math.Max(max.Z, p.Pos.Z + e));
        }
        return (minY, maxY, radius, (min + max) * 0.5);
    }
}
