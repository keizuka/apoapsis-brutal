using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Apoapsis.Core;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>
/// Éditeur de planche de poste (lot 2) : plan 2D à l'échelle de la planche Apollo
/// (1,44 × 0,86 m), contrôles déplaçables à la souris et aimantés à 5 mm, panneau
/// de propriétés (libellé, action, position) et enregistrement direct dans
/// <c>Apoapsis.Core/Data/cockpit/apollo.json</c>.
///
/// Le fichier est la source de vérité du jeu : après enregistrement, relancer le
/// poste (ou le jeu) pour voir la planche reconstruite.
/// </summary>
public static class CockpitEditorUi
{
    private const double HalfU = 0.72, HalfV = 0.43, Snap = 0.005;
    private const float Hit = 22f;
    private static readonly ImInputString LabelField = new(32);
    private static readonly ImInputString NameField = new(32);
    private static readonly List<CockpitControl> Controls = [];
    private static readonly List<CockpitShape> Shapes = [];

    /// <summary>Identifiant de la planche (celui que les pièces déclarent), conservé au fil des enregistrements.</summary>
    private static string _deckId = "apollo/poste";

    // Outil de dessin : 0 = sélection, 1 = plaque, 2 = trait.
    private static int _tool;

    // Forme sélectionnée (index dans Shapes) et décalage de saisie.
    private static int _shapeSelected = -1;
    private static double _shapeGrabU, _shapeGrabV;

    // Pièce à cockpit sélectionnée (pour lui rattacher la planche courante).
    private static string _partFile = "";
    private static bool _syncingPart;
    private static bool _emptyConfirmed;

    /// <summary>Éditeur réduit pour voir tout le poste 3D (APOAPSIS_POSTE_GRAND=1 au lancement).</summary>
    public static bool LargeView;
    private static string _partId = "";
    private static bool _shaping;
    private static (double U, double V) _shapeStart;
    /// <summary>État annulable : contrôles et formes ensemble.</summary>
    private sealed record EditState(List<CockpitControl> Controls, List<CockpitShape> Shapes);

    private static readonly Stack<EditState> Undo = new();

    // Sélection multiple (mode « Multi ») : indices de contrôles.
    private static readonly HashSet<int> Selection = [];
    private static bool _multiMode;
    private static readonly Dictionary<int, (double U, double V)> DragOrigins = [];
    private static double? _guideU, _guideV;

    // Plis de la planche (repris du JSON, réglables ici).
    private static double _fold = 0.32;
    private static double _foldAngle = 25.0;

    // Fond de planche (plaque qui masque le panneau d'origine) et sa taille.
    private static bool _backing;
    private static double _backingW, _backingH;

    // Calque fantôme : planche de référence affichée en transparence.
    private static CockpitDeck? _ghost;
    private static string _ghostFile = "";
    private static readonly ImInputString GhostPath = new(256);


    private static string _path = "";
    private static string _status = "";
    private static bool _loaded;

    /// <summary>Poste 3D derrière l'éditeur (l'éditeur n'occupe plus qu'une bande à gauche).</summary>
    public static bool Preview3D;

    /// <summary>Reconstruit le poste 3D après enregistrement (branché par Program).</summary>
    public static Action? Reload3D;

    /// <summary>Fichier de planche ouvert dans l'éditeur (planche imposée à l'aperçu 3D).</summary>
    public static string? CurrentDeckFile => _path is { Length: > 0 } path ? path : null;

    /// <summary>Change la pièce affichée en 3D (branché par Program).</summary>
    public static Action<string>? SelectPart;

    /// <summary>Pièce du poste au lancement (remplie par Program).</summary>
    public static string InitialPart = "";
    private static int _selected = -1;
    private static int _dragIndex = -1;
    private static double _grabU, _grabV;

    /// <summary>
    /// Mode joueur (éditeur de pièces → « Aménager le poste ») : pièce perso éditée, null en
    /// mode atelier de développement (APOAPSIS_VUE=poste). En mode joueur, seule la planche de
    /// cette pièce (perso/…, dossier du joueur) s'enregistre ; les planches du jeu ne servent
    /// que de modèles à copier.
    /// </summary>
    public static string? PlayerPart { get; private set; }

    /// <summary>Le joueur a fini d'aménager son poste (branché par Program).</summary>
    public static Action? Closed;

    private static List<CockpitDeck>? _gameDecks;

    /// <summary>Ouvre l'éditeur sur la planche d'une pièce perso, devant son poste 3D.</summary>
    public static void OpenForPlayer(PartDesign design)
    {
        PlayerPart = design.Id;
        _partId = design.Id;
        _partFile = "";
        InitialPart = "";
        Preview3D = true;
        LargeView = false;
        Open = true;
        if (!File.Exists(design.DeckPath))
            new CockpitDeck { Id = design.DeckId, Version = 1, Controls = [] }.Save(design.DeckPath);
        Load(design.DeckPath);
        _deckId = design.DeckId;
        _status = Controls.Count == 0 && Shapes.Count == 0
            ? "Poste vide : ajoute des contrôles, ou pars d'une copie d'un poste du jeu."
            : $"Poste de {design.Name}";
    }

    /// <summary>Planche ouverte modifiable : en mode joueur, seulement celle de sa pièce perso.</summary>
    private static bool Writable =>
        PlayerPart is null
        || (CockpitDeck.IsPlayerDeck(_deckId)
            && Path.GetFullPath(Path.GetDirectoryName(_path) ?? "") == Path.GetFullPath(PartDesign.DeckFolder));

    /// <summary>Copie d'une planche du jeu par son identifiant (captures : APOAPSIS_POSTE_COPIE).</summary>
    public static bool CopyFromId(string id)
    {
        if (CockpitDeck.AllEmbedded().FirstOrDefault(d => d.Id == id) is not { } deck)
            return false;
        CopyFrom(deck);
        return true;
    }

    /// <summary>Enregistre et reconstruit le poste 3D (« Appliquer au poste 3D »).</summary>
    public static void ApplyForCapture()
    {
        Save();
        Reload3D?.Invoke();
    }

    /// <summary>Reprend contrôles, formes et plis d'une planche du jeu, sans toucher à son fichier.</summary>
    private static void CopyFrom(CockpitDeck source)
    {
        Snapshot();
        Controls.Clear();
        Shapes.Clear();
        Controls.AddRange(source.Controls);
        Shapes.AddRange(source.Shapes);
        (_fold, _foldAngle) = (source.Fold, source.FoldAngle);
        (_backing, _backingW, _backingH) = (source.Backing, source.BackingWidth, source.BackingHeight);
        _selected = Controls.Count > 0 ? 0 : -1;
        _shapeSelected = -1;
        SyncLabelField();
        _status = $"Copie de {source.Id} : Enregistrer pour la garder dans ton poste (l'original ne change pas).";
    }

    /// <summary>Fenêtre ouverte (APOAPSIS_VUE=poste).</summary>
    public static bool Open { get; set; }

    public static void Build()
    {
        if (!_loaded)
            Load();

        var display = ImGui.GetIO().DisplaySize;
        // Aperçu 3D : l'éditeur reste à gauche pour laisser voir le poste.
        var size = Preview3D
            ? new float2(MathF.Min(display.X * (LargeView ? 0.30f : 0.58f), 900f), display.Y)
            : display;
        ImGui.SetNextWindowPos(new float2(0f, 0f), ImGuiCond.Always);
        ImGui.SetNextWindowSize(size, ImGuiCond.Always);
        const ImGuiWindowFlags flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize
            | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoScrollbar;
        if (!ImGui.Begin("##poste"u8, flags))
        {
            ImGui.End();
            return;
        }

        DrawToolbar();
        ImGui.Separator();
        DrawCanvas(size);
        ImGui.Separator();
        DrawProperties();

        ImGui.End();
    }

    private static void DrawToolbar()
    {
        ImGui.Text($"Planche : {_deckId}   ·   pièce : {(_partId.Length > 0 ? _partId : "—")}");
        ImGui.Text("Glisser un contrôle pour le déplacer (pas de 5 mm)."u8);
        if (ImGui.Button("Ajouter"u8))
        {
            Snapshot();
            Controls.Add(new CockpitControl("toggle", 0.0, 0.0, "none", "NOUVEAU"));
            _selected = Controls.Count - 1;
            SyncLabelField();
        }
        ImGui.SameLine();
        if (ImGui.Button("Écran"u8))
        {
            Snapshot();
            Controls.Add(new CockpitControl("screen", 0.0, -0.30, "none", "ECRAN", 0, "VOL", 0.12, 0.08));
            _selected = Controls.Count - 1;
            SyncLabelField();
        }
        ImGui.SameLine();
        if (ImGui.Button("DSKY"u8))
        {
            Snapshot();
            Controls.Add(new CockpitControl("dsky", -0.205, 0.012, "none", "DSKY"));
            _selected = Controls.Count - 1;
            SyncLabelField();
        }
        ImGui.SameLine();
        if (ImGui.Button("FDAI"u8))
        {
            Snapshot();
            Controls.Add(new CockpitControl("fdai", -0.225, 0.200, "none", "FDAI", 0.055));
            _selected = Controls.Count - 1;
            SyncLabelField();
        }
        ImGui.SameLine();
        if (ImGui.Button("Rotatif"u8))
        {
            Snapshot();
            Controls.Add(new CockpitControl("knob", 0.030, 0.020, "none", "ROT", 0.024));
            _selected = Controls.Count - 1;
            SyncLabelField();
        }
        ImGui.SameLine();
        if (ImGui.Button("Dupliquer"u8) && _selected >= 0)
        {
            Snapshot();
            var source = Controls[_selected];
            Controls.Add(source with { U = source.U + 0.03, Label = source.Label + " 2" });
            _selected = Controls.Count - 1;
            SyncLabelField();
        }
        ImGui.SameLine();
        if (ImGui.Button("Supprimer"u8) && _selected >= 0)
        {
            Snapshot();
            Controls.RemoveAt(_selected);
            _selected = Math.Min(_selected, Controls.Count - 1);
        }
        ImGui.SameLine();
        if (ImGui.Button("Annuler"u8))
            UndoLast();
        if (PlayerPart is not null)
        {
            PlayerToolbar();
            return;
        }
        // Deuxième rangée : planche courante, création, puis les actions de fichier.
        ImGui.SetNextItemWidth(260f);
        if (ImGui.BeginCombo("##planche"u8, DeckName()))
        {
            foreach (var file in Decks())
                if (ImGui.Selectable(Path.GetFileNameWithoutExtension(file), file == _path))
                    Load(file);
            ImGui.EndCombo();
        }
        ImGui.SameLine();
        ImGui.SetNextItemWidth(150f);
        ImGui.InputTextWithHint("##nouvelle"u8, "nouvelle planche"u8, NameField.Buffer, ImGuiInputTextFlags.None);
        ImGui.SameLine();
        if (ImGui.Button("Créer"u8))
        {
            NameField.EvaluateLength();
            var name = Encoding.UTF8.GetString(NameField.ValueSpan).Trim();
            if (name.Length > 0)
            {
                var file = Path.Combine(DeckDirectory(), name + ".json");
                new CockpitDeck { Id = name, Version = 1, Controls = [] }.Save(file);
                Load(file);
                _status = $"Planche créée : {file}";
            }
        }
        if (ImGui.Button("Enregistrer"u8))
            Save();
        ImGui.SameLine();
        if (ImGui.Button("Recharger"u8))
            Load();
        ImGui.SameLine();
        if (ImGui.Button("Appliquer au poste 3D"u8))
        {
            Save();
            Reload3D?.Invoke();
        }

        // Outils de dessin du fond : glisser sur le plan pour poser une plaque ou un trait.
        ImGui.Text("Outil :"u8);
        ImGui.SameLine();
        if (ImGui.Button(_tool == 0 ? "[Sélection]"u8 : "Sélection"u8)) _tool = 0;
        ImGui.SameLine();
        if (ImGui.Button(_tool == 1 ? "[Plaque]"u8 : "Plaque"u8)) _tool = 1;
        ImGui.SameLine();
        if (ImGui.Button(_tool == 2 ? "[Trait]"u8 : "Trait"u8)) _tool = 2;
        ImGui.SameLine();
        if (ImGui.Button("Effacer la dernière forme"u8) && Shapes.Count > 0)
            Shapes.RemoveAt(Shapes.Count - 1);

        // Pièce à cockpit : rattache la planche courante à son module.
        ImGui.Text("Pièce :"u8);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(260f);
        if (ImGui.BeginCombo("##piece"u8, _partId.Length > 0 ? _partId : "(choisir)"))
        {
            foreach (var (file, id, deck) in CockpitParts())
                if (ImGui.Selectable($"{id} — {deck}", file == _partFile))
                {
                    _partFile = file;
                    _partId = id;
                    SwitchToPart(deck);
                }
            ImGui.EndCombo();
        }
        ImGui.SameLine();
        if (ImGui.Button("Rattacher cette planche"u8) && _partFile.Length > 0)
            AttachDeck();
        ImGui.SameLine();
        if (Preview3D && ImGui.Button(LargeView ? "Éditeur large"u8 : "Voir le poste en grand"u8))
            LargeView = !LargeView;

        // Sélection multiple, déplacement fin, alignement, calque de référence.
        if (ImGui.Button(_multiMode ? "[Multi]"u8 : "Multi"u8)) _multiMode = !_multiMode;
        ImGui.SameLine();
        if (ImGui.Button("<"u8)) Nudge(-Snap, 0.0);
        ImGui.SameLine();
        if (ImGui.Button(">"u8)) Nudge(Snap, 0.0);
        ImGui.SameLine();
        if (ImGui.Button("^"u8)) Nudge(0.0, Snap);
        ImGui.SameLine();
        if (ImGui.Button("v"u8)) Nudge(0.0, -Snap);
        ImGui.SameLine();
        if (ImGui.Button("Aligner U"u8)) Align("u");
        ImGui.SameLine();
        if (ImGui.Button("Aligner V"u8)) Align("v");
        ImGui.SameLine();
        if (ImGui.Button("Répartir U"u8)) Distribute(horizontal: true);
        ImGui.SameLine();
        if (ImGui.Button("Répartir V"u8)) Distribute(horizontal: false);

        ImGui.SetNextItemWidth(160f);
        if (ImGui.BeginCombo("##calque"u8, _ghostFile.Length > 0 ? Path.GetFileNameWithoutExtension(_ghostFile) : "calque : aucun"u8))
        {
            if (ImGui.Selectable("aucun"u8, _ghost is null))
            {
                _ghost = null;
                _ghostFile = "";
            }
            foreach (var file in Decks())
                if (ImGui.Selectable(Path.GetFileNameWithoutExtension(file), file == _ghostFile))
                {
                    _ghost = CockpitDeck.LoadFromFile(file);
                    _ghostFile = file;
                }
            ImGui.EndCombo();
        }
        ImGui.SameLine();
        ImGui.SetNextItemWidth(190f);
        ImGui.InputTextWithHint("##calquechemin"u8, "chemin d'une planche .json"u8, GhostPath.Buffer, ImGuiInputTextFlags.None);
        ImGui.SameLine();
        if (ImGui.Button("Calque"u8))
        {
            GhostPath.EvaluateLength();
            var path = Encoding.UTF8.GetString(GhostPath.ValueSpan).Trim();
            if (path.Length > 0 && CockpitDeck.LoadFromFile(path) is { } loaded)
            {
                _ghost = loaded;
                _ghostFile = path;
                _status = $"Calque : {loaded.Id} ({loaded.Controls.Count} contrôles)";
            }
            else
            {
                _status = "Calque illisible : " + path;
            }
        }
        ImGui.SameLine();
        if (ImGui.Checkbox("fond"u8, ref _backing))
            _status = _backing ? "Fond de planche activé" : "Fond de planche retiré";
        if (_backing)
        {
            ImGui.SameLine();
            ImGui.SetNextItemWidth(90f);
            var bw = (float)_backingW;
            if (ImGui.SliderFloat("larg"u8, ref bw, 0.2f, 1.6f, "%.2f"u8))
                _backingW = Math.Round(bw, 3);
            ImGui.SameLine();
            ImGui.SetNextItemWidth(90f);
            var bh = (float)_backingH;
            if (ImGui.SliderFloat("haut"u8, ref bh, 0.2f, 1.0f, "%.2f"u8))
                _backingH = Math.Round(bh, 3);
        }
        ImGui.SameLine();
        ImGui.SetNextItemWidth(100f);
        var foldValue = (float)_fold;
        if (ImGui.SliderFloat("plis"u8, ref foldValue, 0f, 0.60f, "%.2f"u8))
            _fold = Math.Round(foldValue, 3);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(110f);
        var angleValue = (float)_foldAngle;
        if (ImGui.SliderFloat("angle"u8, ref angleValue, 0f, 60f, "%.0f"u8))
            _foldAngle = Math.Round(angleValue);
    }

    /// <summary>Mode joueur : copie d'un poste du jeu, enregistrer, appliquer, terminer, plis.</summary>
    private static void PlayerToolbar()
    {
        // Planches du jeu qui ont des contrôles (les postes modélisés, Mercury, Gemini, LM, ne
        // sont pas des planches : on les choisit comme intérieur dans l'éditeur de pièces).
        _gameDecks ??= [.. CockpitDeck.AllEmbedded().Where(d => d.Controls.Count + d.Shapes.Count > 0 && !d.Id.StartsWith("test", StringComparison.Ordinal))];
        ImGui.SetNextItemWidth(260f);
        if (ImGui.BeginCombo("##copie"u8, "Partir d'une copie de..."u8))
        {
            foreach (var deck in _gameDecks)
                if (ImGui.Selectable($"{deck.Id}  ({deck.Controls.Count} contrôles)##{deck.Id}"))
                    CopyFrom(deck);
            ImGui.EndCombo();
        }
        ImGui.SameLine();
        if (ImGui.Button("Vider"u8))
        {
            Snapshot();
            Controls.Clear();
            Shapes.Clear();
            _selected = -1;
            _shapeSelected = -1;
        }
        if (ImGui.Button("Enregistrer"u8))
            Save();
        ImGui.SameLine();
        if (ImGui.Button("Appliquer au poste 3D"u8))
        {
            Save();
            Reload3D?.Invoke();
        }
        ImGui.SameLine();
        if (ImGui.Button("Revenir à l'enregistré"u8))
            Load(_path);
        ImGui.SameLine();
        if (ImGui.Button(LargeView ? "Éditeur large"u8 : "Voir le poste en grand"u8))
            LargeView = !LargeView;
        ImGui.SameLine();
        if (ImGui.Button("Terminer"u8))
        {
            Save();
            Open = false;
            Preview3D = false;
            PlayerPart = null;
            Closed?.Invoke();
        }

        ImGui.Text("Outil :"u8);
        ImGui.SameLine();
        if (ImGui.Button(_tool == 0 ? "[Sélection]"u8 : "Sélection"u8)) _tool = 0;
        ImGui.SameLine();
        if (ImGui.Button(_tool == 1 ? "[Plaque]"u8 : "Plaque"u8)) _tool = 1;
        ImGui.SameLine();
        if (ImGui.Button(_tool == 2 ? "[Trait]"u8 : "Trait"u8)) _tool = 2;
        ImGui.SameLine();
        if (ImGui.Button("Effacer la dernière forme"u8) && Shapes.Count > 0)
            Shapes.RemoveAt(Shapes.Count - 1);
        ImGui.SameLine();
        if (ImGui.Button(_multiMode ? "[Multi]"u8 : "Multi"u8)) _multiMode = !_multiMode;
        ImGui.SameLine();
        if (ImGui.Button("Aligner U"u8)) Align("u");
        ImGui.SameLine();
        if (ImGui.Button("Aligner V"u8)) Align("v");
        ImGui.SameLine();
        if (ImGui.Checkbox("fond"u8, ref _backing))
            _status = _backing ? "Fond de planche activé" : "Fond de planche retiré";
        ImGui.SetNextItemWidth(100f);
        var foldValue = (float)_fold;
        if (ImGui.SliderFloat("plis"u8, ref foldValue, 0f, 0.60f, "%.2f"u8))
            _fold = Math.Round(foldValue, 3);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(110f);
        var angleValue = (float)_foldAngle;
        if (ImGui.SliderFloat("angle"u8, ref angleValue, 0f, 60f, "%.0f"u8))
            _foldAngle = Math.Round(angleValue);
        if (_backing)
        {
            ImGui.SameLine();
            ImGui.SetNextItemWidth(90f);
            var bw = (float)_backingW;
            if (ImGui.SliderFloat("larg"u8, ref bw, 0.2f, 1.6f, "%.2f"u8))
                _backingW = Math.Round(bw, 3);
            ImGui.SameLine();
            ImGui.SetNextItemWidth(90f);
            var bh = (float)_backingH;
            if (ImGui.SliderFloat("haut"u8, ref bh, 0.2f, 1.0f, "%.2f"u8))
                _backingH = Math.Round(bh, 3);
        }
    }

    /// <summary>Sélectionne un contrôle depuis l'aperçu 3D (clic sur un interrupteur).</summary>
    public static void SelectFrom3D(int index)
    {
        if (!_loaded)
            Load();
        if (index < 0 || index >= Controls.Count)
            return;
        _selected = index;
        _shapeSelected = -1;
        _multiMode = false;
        Selection.Clear();
        Selection.Add(index);
        SyncLabelField();
        _status = $"3D : contrôle {index + 1} sélectionné ({Controls[index].Label})";
    }

    /// <summary>Déplace la sélection (ou le contrôle courant) d'un pas de 5 mm.</summary>
    private static void Nudge(double du, double dv)
    {
        var targets = (Selection.Count > 0 ? Selection : new HashSet<int> { _selected })
            .Where(i => i >= 0 && i < Controls.Count).ToList();
        if (targets.Count == 0)
            return;
        Snapshot();
        foreach (var i in targets)
            Controls[i] = Controls[i] with
            {
                U = Math.Clamp(Round(Controls[i].U + du), -HalfU, HalfU),
                V = Math.Clamp(Round(Controls[i].V + dv), -HalfV, HalfV),
            };
        _status = $"{targets.Count} contrôle(s) déplacé(s)";
    }

    /// <summary>Aligne la sélection sur la même colonne (u) ou la même ligne (v).</summary>
    private static void Align(string axis)
    {
        var targets = Selection.Where(i => i >= 0 && i < Controls.Count).OrderBy(i => i).ToList();
        if (targets.Count < 2)
        {
            _status = "Multi : sélectionne au moins deux contrôles";
            return;
        }
        Snapshot();
        if (axis == "u")
        {
            var target = Round(targets.Average(i => Controls[i].U));
            foreach (var i in targets)
                Controls[i] = Controls[i] with { U = Math.Clamp(target, -HalfU, HalfU) };
        }
        else
        {
            var target = Round(targets.Average(i => Controls[i].V));
            foreach (var i in targets)
                Controls[i] = Controls[i] with { V = Math.Clamp(target, -HalfV, HalfV) };
        }
        _status = $"{targets.Count} contrôles alignés ({axis})";
    }

    /// <summary>Répartit la sélection régulièrement entre le premier et le dernier.</summary>
    private static void Distribute(bool horizontal)
    {
        var targets = Selection.Where(i => i >= 0 && i < Controls.Count).ToList();
        if (targets.Count < 3)
        {
            _status = "Multi : sélectionne au moins trois contrôles";
            return;
        }
        Snapshot();
        var ordered = targets
            .OrderBy(i => horizontal ? Controls[i].U : Controls[i].V)
            .ToList();
        var first = horizontal ? Controls[ordered[0]].U : Controls[ordered[0]].V;
        var last = horizontal ? Controls[ordered[^1]].U : Controls[ordered[^1]].V;
        var step = (last - first) / (ordered.Count - 1);
        for (var k = 1; k < ordered.Count - 1; k++)
        {
            var value = Round(first + step * k);
            var i = ordered[k];
            Controls[i] = horizontal
                ? Controls[i] with { U = value }
                : Controls[i] with { V = value };
        }
        _status = $"{ordered.Count} contrôles répartis";
    }

    private static string PartsDirectory() =>
        PartCatalog.SourceDirectory()
        ?? Path.Combine(Directory.GetCurrentDirectory(), "Apoapsis.Core", "Data", "parts");

    /// <summary>Pièces à module cockpit : fichier, id, planche déclarée.</summary>
    private static IEnumerable<(string File, string Id, string Deck)> CockpitParts()
    {
        var dir = PartsDirectory();
        if (!Directory.Exists(dir))
            yield break;
        foreach (var file in Directory.GetFiles(dir, "*.json").OrderBy(Path.GetFileName))
        {
            JsonNode? node = null;
            try
            {
                node = JsonNode.Parse(File.ReadAllText(file));
            }
            catch (JsonException)
            {
            }

            if (node?["id"]?.GetValue<string>() is not { Length: > 0 } id)
                continue;
            foreach (var module in node["modules"]?.AsArray() ?? [])
                if (module?["type"]?.GetValue<string>() == "cockpit")
                    yield return (file, id, module["deck"]?.GetValue<string>() ?? "");
        }
    }

    /// <summary>Change la pièce de travail : aperçu 3D et planche chargée suivent.</summary>
    private static void SwitchToPart(string deckId)
    {
        SelectPart?.Invoke(_partId);
        if (deckId.Length == 0)
        {
            _status = $"Pièce {_partId} : aucune planche déclarée";
            return;
        }
        // Plusieurs planches déclarées (gemini) : on édite la première.
        deckId = deckId.Split(';')[0].Trim();
        if (CockpitDeck.FindSourceFile(deckId) is not { } file)
        {
            // Aucun fichier : on repart d'une planche vide au bon nom, pour ne pas
            // éditer la planche d'une autre pièce sans le voir.
            _deckId = deckId;
            _path = Path.Combine(DeckDirectory(), deckId.Split('/')[^1] + ".json");
            Controls.Clear();
            Shapes.Clear();
            _selected = -1;
            _shapeSelected = -1;
            _status = $"Planche {deckId} absente : Enregistrer la créera";
            return;
        }
        if (file != _path)
            Load(file);
        _deckId = deckId;
        _status = $"Pièce {_partId} → planche {deckId}";
    }

    /// <summary>Écrit l'identifiant de la planche dans le module cockpit de la pièce.</summary>
    private static void AttachDeck()
    {
        try
        {
            var node = JsonNode.Parse(File.ReadAllText(_partFile));
            foreach (var module in node?["modules"]?.AsArray() ?? [])
                if (module?["type"]?.GetValue<string>() == "cockpit")
                    module["deck"] = _deckId;
            File.WriteAllText(_partFile, node!.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
            _status = $"Planche {_deckId} rattachée à {_partId} (au prochain lancement)";
        }
        catch (Exception ex)
        {
            _status = $"Échec : {ex.Message}";
        }
    }

    private static void DrawCanvas(float2 display)
    {
        var width = MathF.Min(display.X - 40f, 1020f);
        var height = width * 0.86f / 1.44f;
        var scale = width / 1.44f;

        if (!ImGui.BeginChild("##plan"u8, new float2(width, height), ImGuiChildFlags.Borders))
        {
            ImGui.EndChild();
            return;
        }

        var origin = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(origin, origin + new float2(width, height), new ImColor8(32, 34, 36, 255));

        // Formes du fond (plaques et traits dessinés à la souris), sous les contrôles.
        for (var si = 0; si < Shapes.Count; si++)
        {
            var shape = Shapes[si];
            var a = origin + new float2((float)((shape.U - shape.Width * 0.5 + HalfU) * scale),
                (float)((HalfV - shape.V - shape.Height * 0.5) * scale));
            var b = origin + new float2((float)((shape.U + shape.Width * 0.5 + HalfU) * scale),
                (float)((HalfV - shape.V + shape.Height * 0.5) * scale));
            var fill = ShapeColor(shape.Color);
            if (Math.Abs(shape.Rotation % 180.0) > 1e-6)
            {
                // Quart de tour dans le plan : quatre coins tournés autour du centre.
                var rad = shape.Rotation * Math.PI / 180.0;
                var (cs, sn) = (Math.Cos(rad), Math.Sin(rad));
                float2 Corner(double dx, double dy) => origin + new float2(
                    (float)((shape.U + dx * cs - dy * sn + HalfU) * scale),
                    (float)((HalfV - (shape.V + dx * sn + dy * cs)) * scale));
                var hw = shape.Width * 0.5;
                var hh = shape.Height * 0.5;
                dl.AddQuadFilled(Corner(-hw, -hh), Corner(hw, -hh), Corner(hw, hh), Corner(-hw, hh), fill);
            }
            else if (shape.Kind == "line")
                dl.AddLine(a, b, fill, 2f);
            else
                dl.AddRectFilled(a, b, fill, 2f);
            if (si == _shapeSelected)
                dl.AddRect(a - new float2(2f, 2f), b + new float2(2f, 2f), new ImColor8(240, 200, 90, 220), 1.5f);
        }

        // Calque fantôme : la planche de référence en contours fins.
        if (_ghost is not null)
        {
            var ghost = new ImColor8(120, 170, 210, 110);
            foreach (var control in _ghost.Controls)
            {
                var p0 = origin + new float2((float)((control.U + HalfU) * scale), (float)((HalfV - control.V) * scale));
                dl.AddCircle(p0, 5f, ghost, 12, 1f);
                if (control.Label.Length > 0)
                    dl.AddText(p0 + new float2(6f, -6f), new ImColor8(130, 180, 220, 140), control.Label);
            }
            foreach (var shape in _ghost.Shapes)
            {
                var a0 = origin + new float2((float)((shape.U - shape.Width * 0.5 + HalfU) * scale),
                    (float)((HalfV - shape.V - shape.Height * 0.5) * scale));
                var b0 = origin + new float2((float)((shape.U + shape.Width * 0.5 + HalfU) * scale),
                    (float)((HalfV - shape.V + shape.Height * 0.5) * scale));
                dl.AddRect(a0, b0, ghost, 1f);
            }
        }

        // Grille : 5 cm fin, 25 cm épais ; axes au centre ; plis de la planche.
        for (var m = -0.70; m <= 0.70; m += 0.05)
        {
            var x = origin.X + (float)((m + HalfU) * scale);
            var major = Math.Abs(m % 0.25) < 1e-6;
            dl.AddLine(new float2(x, origin.Y), new float2(x, origin.Y + height),
                new ImColor8(52, 56, 58, 255), major ? 1.5f : 1f);
        }
        for (var m = -0.40; m <= 0.40; m += 0.05)
        {
            var y = origin.Y + (float)((HalfV - m) * scale);
            var major = Math.Abs(m % 0.25) < 1e-6;
            dl.AddLine(new float2(origin.X, y), new float2(origin.X + width, y),
                new ImColor8(52, 56, 58, 255), major ? 1.5f : 1f);
        }
        dl.AddLine(origin + new float2(width * 0.5f, 0f), origin + new float2(width * 0.5f, height), new ImColor8(80, 84, 86, 255), 2f);
        dl.AddLine(origin + new float2(0f, height * 0.5f), origin + new float2(width, height * 0.5f), new ImColor8(80, 84, 86, 255), 2f);

        // Contrôles : boutons invisibles posés sur le plan, dessin par-dessus.
        for (var i = 0; i < Controls.Count; i++)
        {
            var control = Controls[i];
            var center = origin + new float2(
                (float)((control.U + HalfU) * scale),
                (float)((HalfV - control.V) * scale));
            var hitW = control.Kind == "screen" ? (float)Math.Max(control.Width, 0.02) * scale : Hit;
            var hitH = control.Kind == "screen" ? (float)Math.Max(control.Height, 0.02) * scale : Hit;
            ImGui.SetCursorScreenPos(center - new float2(hitW * 0.5f, hitH * 0.5f));
            var clicked = ImGui.InvisibleButton($"##ctl{i}", new float2(hitW, hitH));
            var hovered = ImGui.IsItemHovered();
            var active = ImGui.IsItemActive();

            if (clicked)
            {
                _shapeSelected = -1;
                if (_multiMode)
                {
                    if (!Selection.Add(i))
                        Selection.Remove(i);
                }
                else
                {
                    Selection.Clear();
                    Selection.Add(i);
                }
                _selected = i;
                SyncLabelField();
            }

            if (active && Selection.Contains(i))
            {
                var mouse = ImGui.GetIO().MousePos - origin;
                var u = mouse.X / scale - HalfU;
                var v = HalfV - mouse.Y / scale;
                if (_dragIndex != i)
                {
                    Snapshot();
                    _dragIndex = i;
                    _grabU = u - control.U;
                    _grabV = v - control.V;
                    DragOrigins.Clear();
                    foreach (var j in Selection)
                        if (j >= 0 && j < Controls.Count)
                            DragOrigins[j] = (Controls[j].U, Controls[j].V);
                }
                var (targetU, targetV) = SnapToGuides(i,
                    Math.Clamp(Round(u - _grabU), -HalfU, HalfU),
                    Math.Clamp(Round(v - _grabV), -HalfV, HalfV));
                if (DragOrigins.TryGetValue(i, out var origin0))
                {
                    var dU = targetU - origin0.U;
                    var dV = targetV - origin0.V;
                    foreach (var (j, start) in DragOrigins)
                        Controls[j] = Controls[j] with
                        {
                            U = Math.Clamp(Round(start.U + dU), -HalfU, HalfU),
                            V = Math.Clamp(Round(start.V + dV), -HalfV, HalfV),
                        };
                }
            }
            if (_dragIndex == i && !active)
            {
                _dragIndex = -1;
                DragOrigins.Clear();
                _guideU = null;
                _guideV = null;
            }

            var halfW = control.Kind == "screen" ? (float)(Math.Max(control.Width, 0.02) * scale * 0.5) : 9f;
            var halfH = control.Kind == "screen" ? (float)(Math.Max(control.Height, 0.02) * scale * 0.5) : 9f;
            var half = halfW; // compatibilite dessin
            var fill = i == _selected
                ? new ImColor8(90, 200, 245, 255)
                : hovered ? new ImColor8(220, 222, 215, 255) : new ImColor8(150, 156, 150, 255);
            var min = center - new float2(halfW, halfH);
            var max = center + new float2(halfW, halfH);
            if (control.Kind == "screen")
            {
                dl.AddRectFilled(min, max, new ImColor8(6, 18, 10, 255), 2f);
                dl.AddRect(min, max, fill, 2f);
                dl.AddText(ImGui.GetFont(), 11f, min + new float2(3f, 3f), new ImColor8(90, 220, 140, 255), control.Arg);
            }
            else
            {
                dl.AddRectFilled(min, max, fill, 3f);
                dl.AddRect(min, max, new ImColor8(20, 22, 22, 255), 3f);
                dl.AddText(ImGui.GetFont(), 11f, center + new float2(-halfW, halfH + 2f), new ImColor8(200, 205, 200, 255), control.Label);
            }
        }

        // Fond cliquable en dernier : les contrôles, soumis avant lui, gardent la
        // priorité de survol et de clic (sinon le fond avalerait le glisser).
        ImGui.SetCursorScreenPos(origin);
        ImGui.InvisibleButton("##fond"u8, new float2(width, height));
        var mouseUv = ImGui.GetIO().MousePos - origin;
        var uu = mouseUv.X / scale - HalfU;
        var vv = HalfV - mouseUv.Y / scale;
        if (_tool == 0 && ImGui.IsItemActivated())
        {
            // Sélection d'une forme, puis glisser pour la déplacer.
            _shapeSelected = HitShape(uu, vv);
            if (_shapeSelected >= 0)
            {
                Snapshot();
                _selected = -1;
                _shapeGrabU = uu - Shapes[_shapeSelected].U;
                _shapeGrabV = vv - Shapes[_shapeSelected].V;
            }
        }
        if (_tool == 0 && _shapeSelected >= 0 && ImGui.IsItemActive())
        {
            var s = Shapes[_shapeSelected];
            Shapes[_shapeSelected] = s with
            {
                U = Math.Clamp(Round(uu - _shapeGrabU), -HalfU, HalfU),
                V = Math.Clamp(Round(vv - _shapeGrabV), -HalfV, HalfV),
            };
        }
        if (_tool != 0 && ImGui.IsItemActivated())
        {
            _shaping = true;
            _shapeStart = (Math.Clamp(uu, -HalfU, HalfU), Math.Clamp(vv, -HalfV, HalfV));
        }
        if (_shaping && ImGui.IsItemActive())
        {
            var a = origin + new float2((float)((_shapeStart.U + HalfU) * scale), (float)((HalfV - _shapeStart.V) * scale));
            var b = origin + new float2((float)((Math.Clamp(uu, -HalfU, HalfU) + HalfU) * scale), (float)((HalfV - Math.Clamp(vv, -HalfV, HalfV)) * scale));
            // Trait : segment de l'origine au curseur ; plaque : rectangle de sélection.
            if (_tool == 2)
                dl.AddLine(a, b, new ImColor8(240, 200, 90, 220), 2f);
            else
                dl.AddRect(a, b, new ImColor8(240, 200, 90, 220), 1.5f);
        }
        if (_shaping && ImGui.IsItemDeactivated())
        {
            _shaping = false;
            var u1 = Math.Clamp(uu, -HalfU, HalfU);
            var v1 = Math.Clamp(vv, -HalfV, HalfV);
            var w = Math.Abs(u1 - _shapeStart.U);
            var h = Math.Abs(v1 - _shapeStart.V);
            if (_tool == 2)
            {
                // Un trait est un segment : longueur, épaisseur et angle du glisser.
                var du = u1 - _shapeStart.U;
                var dv = v1 - _shapeStart.V;
                var length = Math.Sqrt(du * du + dv * dv);
                if (length > 0.02)
                {
                    Snapshot();
                    var angle = Math.Atan2(dv, du) * 180.0 / Math.PI;
                    Shapes.Add(new CockpitShape("line", Round((_shapeStart.U + u1) * 0.5), Round((_shapeStart.V + v1) * 0.5),
                        Math.Round(length, 3), 0.004, Math.Round(angle, 1)));
                    _status = $"Trait ajouté ({length * 100.0:0} cm, {angle:0}°) — {Shapes.Count} formes";
                }
            }
            else if (w > 0.015 && h > 0.004)
            {
                Snapshot();
                Shapes.Add(new CockpitShape("plate",
                    (_shapeStart.U + u1) * 0.5, (_shapeStart.V + v1) * 0.5, Round(w), Round(h)));
                _status = $"Plaque ajoutée ({Shapes.Count} formes)";
            }
        }
        else if (ImGui.IsItemClicked())
        {
            _selected = -1;
            Selection.Clear();
        }

        // Guides d'alignement pendant un glisser.
        if (_guideU is { } gu)
        {
            var x = origin.X + (float)((gu + HalfU) * scale);
            dl.AddLine(new float2(x, origin.Y), new float2(x, origin.Y + height),
                new ImColor8(240, 200, 90, 170), 1f);
        }
        if (_guideV is { } gv)
        {
            var y = origin.Y + (float)((HalfV - gv) * scale);
            dl.AddLine(new float2(origin.X, y), new float2(origin.X + width, y),
                new ImColor8(240, 200, 90, 170), 1f);
        }

        ImGui.EndChild();
    }

    private static void DrawProperties()
    {
        if (_tool == 0 && _shapeSelected >= 0 && _shapeSelected < Shapes.Count && _selected < 0)
        {
            DrawShapeProperties();
            return;
        }
        if (_selected < 0 || _selected >= Controls.Count)
        {
            ImGui.Text("Sélectionne un contrôle sur le plan."u8);
            ImGui.SameLine();
            ImGui.Text(_status);
            return;
        }

        var control = Controls[_selected];
        ImGui.Text($"Contrôle {_selected + 1} / {Controls.Count}");
        ImGui.SetNextItemWidth(220f);
        if (ImGui.InputTextWithHint("##libelle"u8, "Libellé"u8, LabelField.Buffer, ImGuiInputTextFlags.None))
        {
            LabelField.EvaluateLength();
            var label = Encoding.UTF8.GetString(LabelField.ValueSpan).Trim();
            Controls[_selected] = control with { Label = label };
        }

        if (control.Kind == "screen")
        {
            ImGui.SetNextItemWidth(160f);
            if (ImGui.BeginCombo("Page"u8, control.Arg))
            {
                foreach (var page in new[] { "VOL", "SYS", "TEL" })
                    if (ImGui.Selectable(page, control.Arg == page))
                        Controls[_selected] = control with { Arg = page };
                ImGui.EndCombo();
            }

            var largeur = (float)(control.Width > 0.0 ? control.Width : 0.12);
            var hauteur = (float)(control.Height > 0.0 ? control.Height : 0.08);
            ImGui.SetNextItemWidth(240f);
            if (ImGui.SliderFloat("largeur (m)"u8, ref largeur, 0.04f, 0.30f, "%.3f"u8))
                Controls[_selected] = control with { Width = Math.Max(largeur, 0.04f) };
            ImGui.SetNextItemWidth(240f);
            if (ImGui.SliderFloat("hauteur (m)"u8, ref hauteur, 0.03f, 0.20f, "%.3f"u8))
                Controls[_selected] = control with { Height = Math.Max(hauteur, 0.03f) };
        }
        else
        {
            ImGui.SetNextItemWidth(180f);
            if (ImGui.BeginCombo("Action"u8, control.Action))
            {
                foreach (var action in CockpitActions.Names)
                    if (ImGui.Selectable(action, control.Action == action))
                        Controls[_selected] = control with { Action = action };
                ImGui.EndCombo();
            }

            var param = (int)Math.Round(control.Param);
            ImGui.SetNextItemWidth(100f);
            if (ImGui.InputInt("param"u8, ref param))
                Controls[_selected] = control with { Param = Math.Clamp(param, 0, 99) };
        }

        control = Controls[_selected];

        var u = (float)control.U;
        var v = (float)control.V;
        ImGui.SetNextItemWidth(240f);
        if (ImGui.SliderFloat("u (m)"u8, ref u, (float)-HalfU, (float)HalfU, "%.3f"u8))
            Controls[_selected] = control with { U = Math.Clamp(Round(u), -HalfU, HalfU) };
        ImGui.SetNextItemWidth(240f);
        if (ImGui.SliderFloat("v (m)"u8, ref v, (float)-HalfV, (float)HalfV, "%.3f"u8))
            Controls[_selected] = control with { V = Math.Clamp(Round(v), -HalfV, HalfV) };

        if (control.Kind == "toggle")
        {
            ImGui.SameLine();
            ImGui.Text($"garde {control.Rotation:0}°");
            ImGui.SameLine();
            if (ImGui.Button("Pivoter 90°"u8))
                Controls[_selected] = control with { Rotation = (control.Rotation + 90.0) % 360.0 };
        }

        ImGui.SameLine();
        ImGui.Text(_status);
    }

    /// <summary>Propriétés d'une forme : position, taille, rotation, couleur.</summary>
    private static void DrawShapeProperties()
    {
        var shape = Shapes[_shapeSelected];
        ImGui.Text($"Forme {_shapeSelected + 1} / {Shapes.Count} — {(shape.Kind == "line" ? "trait" : "plaque")}");

        var u = (float)shape.U;
        ImGui.SetNextItemWidth(240f);
        if (ImGui.SliderFloat("u (m)"u8, ref u, (float)-HalfU, (float)HalfU, "%.3f"u8))
            Shapes[_shapeSelected] = shape with { U = Math.Clamp(Round(u), -HalfU, HalfU) };
        var v = (float)shape.V;
        ImGui.SetNextItemWidth(240f);
        if (ImGui.SliderFloat("v (m)"u8, ref v, (float)-HalfV, (float)HalfV, "%.3f"u8))
            Shapes[_shapeSelected] = shape with { V = Math.Clamp(Round(v), -HalfV, HalfV) };

        var w = (float)shape.Width;
        ImGui.SetNextItemWidth(240f);
        if (ImGui.SliderFloat("largeur (m)"u8, ref w, 0.004f, 1.40f, "%.3f"u8))
            Shapes[_shapeSelected] = shape with { Width = Math.Max(Round(w), 0.004) };
        var h = (float)shape.Height;
        ImGui.SetNextItemWidth(240f);
        if (ImGui.SliderFloat("hauteur (m)"u8, ref h, 0.002f, 0.80f, "%.3f"u8))
            Shapes[_shapeSelected] = shape with { Height = Math.Max(Round(h), 0.002) };

        ImGui.SameLine();
        ImGui.Text($"rotation {shape.Rotation:0}°");
        ImGui.SameLine();
        if (ImGui.Button("Pivoter 90°"u8))
            Shapes[_shapeSelected] = shape with { Rotation = (shape.Rotation + 90.0) % 360.0 };
        ImGui.SameLine();
        if (ImGui.Button("Supprimer la forme"u8))
        {
            Snapshot();
            Shapes.RemoveAt(_shapeSelected);
            _shapeSelected = -1;
            return;
        }

        ImGui.SetNextItemWidth(160f);
        if (ImGui.BeginCombo("Couleur"u8, shape.Color))
        {
            foreach (var color in new[] { "panel", "dark", "red", "white", "black" })
                if (ImGui.Selectable(color, shape.Color == color))
                    Shapes[_shapeSelected] = shape with { Color = color };
            ImGui.EndCombo();
        }

        ImGui.SameLine();
        ImGui.Text(_status);
    }

    /// <summary>Couleur d'une forme (mêmes noms que côté jeu).</summary>
    private static ImColor8 ShapeColor(string name) => name switch
    {
        "dark" => new ImColor8(40, 42, 43, 255),
        "red" => new ImColor8(120, 28, 22, 255),
        "white" => new ImColor8(206, 206, 200, 255),
        "black" => new ImColor8(12, 12, 14, 255),
        _ => new ImColor8(96, 98, 96, 255),
    };

    /// <summary>Aimante le déplacement au centre (u ou v) d'un contrôle non sélectionné,
    /// et retient les lignes de guide à dessiner.</summary>
    private static (double U, double V) SnapToGuides(int moving, double u, double v)
    {
        _guideU = null;
        _guideV = null;
        const double tolerance = 0.008;
        var bestU = tolerance;
        var bestV = tolerance;
        for (var j = 0; j < Controls.Count; j++)
        {
            if (j == moving || Selection.Contains(j))
                continue;
            var other = Controls[j];
            var dU = Math.Abs(other.U - u);
            if (dU < bestU)
            {
                bestU = dU;
                _guideU = other.U;
            }
            var dV = Math.Abs(other.V - v);
            if (dV < bestV)
            {
                bestV = dV;
                _guideV = other.V;
            }
        }
        return (_guideU ?? u, _guideV ?? v);
    }

    /// <summary>Forme sous le curseur (la plus récente d'abord).</summary>
    private static int HitShape(double u, double v)
    {
        for (var i = Shapes.Count - 1; i >= 0; i--)
        {
            var s = Shapes[i];
            if (Math.Abs(u - s.U) <= s.Width * 0.5 + 0.004 && Math.Abs(v - s.V) <= s.Height * 0.5 + 0.004)
                return i;
        }
        return -1;
    }

    /// <summary>Dossier des planches : celui du dépôt (indépendant du lancement), sinon
    /// celui du fichier ouvert.</summary>
    private static string DeckDirectory() =>
        CockpitDeck.SourceDirectory()
        ?? (Path.GetDirectoryName(_path) is { Length: > 0 } dir
            ? dir
            : Path.Combine(Directory.GetCurrentDirectory(), "Apoapsis.Core", "Data", "cockpit"));

    private static string DeckName() => _path is { Length: > 0 } ? Path.GetFileNameWithoutExtension(_path) : "aucune";

    private static IEnumerable<string> Decks()
    {
        var dir = DeckDirectory();
        return Directory.Exists(dir)
            ? Directory.GetFiles(dir, "*.json").OrderBy(Path.GetFileName)
            : [];
    }

    private static void Load(string? path = null)
    {
        // On garde la planche ouverte si elle existe encore (Recharger ne doit pas
        // sauter sur la planche d'une autre pièce via l'environnement).
        _path = path ?? (File.Exists(_path) ? _path : FindDeckFile());
        var fromDisk = CockpitDeck.LoadFromFile(_path);
        var deck = fromDisk ?? CockpitDeck.LoadEmbedded("apollo/poste");
        Controls.Clear();
        Shapes.Clear();
        if (deck is not null)
        {
            Controls.AddRange(deck.Controls);
            Shapes.AddRange(deck.Shapes);
            _deckId = deck.Id;
            _fold = deck.Fold;
            _foldAngle = deck.FoldAngle;
            _backing = deck.Backing;
            _backingW = deck.BackingWidth;
            _backingH = deck.BackingHeight;
            // Une planche vide ne dessine rien : le poste garde son panneau d'origine.
            if (deck.Controls.Count == 0 && deck.Shapes.Count == 0)
                _status = $"Planche {deck.Id} vide : le poste garde son panneau d'origine";
        }
        _loaded = true;
        _selected = Controls.Count > 0 ? 0 : -1;
        _shapeSelected = -1;
        _dragIndex = -1;
        Undo.Clear();
        SyncLabelField();
        if (_partId.Length == 0 && InitialPart.Length > 0)
        {
            foreach (var (file, id, declared) in CockpitParts())
                if (id == InitialPart)
                {
                    _partFile = file;
                    _partId = id;
                    if (declared.Length > 0 && declared.Split(';')[0].Trim() != _deckId && !_syncingPart)
                    {
                        // La pièce du poste n'utilise pas la planche chargée : on bascule
                        // dessus, sinon on éditerait la planche d'une autre pièce.
                        _syncingPart = true;
                        SwitchToPart(declared);
                        _syncingPart = false;
                    }
                    break;
                }
        }
        _status = fromDisk is null
            ? "Fichier absent : planche lue dans l'assembly. Enregistrer créera le fichier."
            : $"Chargé : {_path}";
    }

    private static void Save()
    {
        if (!Writable)
        {
            _status = "Ce poste est celui d'une pièce du jeu : il ne se modifie pas (pars d'une copie).";
            return;
        }
        // Garde-fou : ne pas écraser une planche remplie par une planche vide (un
        // changement de pièce vide l'éditeur ; il faut confirmer).
        if (Controls.Count == 0 && Shapes.Count == 0 && File.Exists(_path) && new FileInfo(_path).Length > 40)
        {
            if (!_emptyConfirmed)
            {
                _emptyConfirmed = true;
                _status = $"Planche vide : cliquer à nouveau pour écraser {Path.GetFileName(_path)}";
                return;
            }
        }
        _emptyConfirmed = false;
        var deck = new CockpitDeck
        {
            Id = _deckId,
            Version = 1,
            Controls = Controls.ToList(),
            Shapes = Shapes.ToList(),
            Fold = _fold,
            FoldAngle = _foldAngle,
            Backing = _backing,
            BackingWidth = _backingW,
            BackingHeight = _backingH,
        };
        try
        {
            deck.Save(_path);
            _status = $"Enregistré : {_path}";
        }
        catch (Exception ex)
        {
            _status = $"Échec : {ex.Message}";
        }
    }

    private static void Snapshot()
    {
        Undo.Push(new EditState(Controls.ToList(), Shapes.ToList()));
        if (Undo.Count > 50)
            Undo.TrimExcess();
    }

    private static void UndoLast()
    {
        if (Undo.Count == 0)
            return;
        var previous = Undo.Pop();
        Controls.Clear();
        Controls.AddRange(previous.Controls);
        Shapes.Clear();
        Shapes.AddRange(previous.Shapes);
        _selected = Math.Min(_selected, Controls.Count - 1);
        _shapeSelected = Math.Min(_shapeSelected, Shapes.Count - 1);
        Selection.Clear();
        if (_selected >= 0)
            Selection.Add(_selected);
        SyncLabelField();
    }

    private static void SyncLabelField()
    {
        if (_selected < 0 || _selected >= Controls.Count)
        {
            LabelField.Clear();
            return;
        }
        LabelField.SetValue(Encoding.UTF8.GetBytes(Controls[_selected].Label));
    }

    private static double Round(double value) => Math.Round(value / Snap) * Snap;

    /// <summary>Fichier de planche édité : dépôt si on le trouve, sinon dossier de l'exécutable.</summary>
    private static string FindDeckFile()
    {
        if (Environment.GetEnvironmentVariable("APOAPSIS_POSTE") is { Length: > 0 } forced)
            return forced;
        var starts = new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() };
        foreach (var start in starts)
        {
            var dir = new DirectoryInfo(start);
            for (var i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
            {
                var candidate = Path.Combine(dir.FullName, "Apoapsis.Core", "Data", "cockpit", "apollo.json");
                if (File.Exists(candidate))
                    return candidate;
            }
        }
        return Path.Combine(AppContext.BaseDirectory, "Data", "cockpit", "apollo.json");
    }
}
