using Apoapsis.Core;
using Apoapsis.Game;
using Apoapsis.Render;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>
/// Menu principal (au lancement et sur Échap) : la Terre vue de l'orbite défile en
/// fond ; à gauche le titre et les choix — reprendre le vol, charger la sauvegarde
/// rapide, assembler une fusée (VAB) ou un avion (hangar), vol rapide (un plan, un
/// site, et c'est parti), options, quitter.
/// </summary>
public static class MenuUi
{
    // Au lancement, le choix jeu / éditeur (Launch) ; côté jeu, l'accueil (reprendre, Jouer,
    // Construire, Sauvegardes, Options, Quitter) et ses sous-menus ; côté éditeur, ses outils.
    private enum Page { Launch, Main, Editor, Play, Build, Archives, QuickFlight, Options, Multiplayer, Tutorials, Saves, Journal, Logbook }

    private static Page _page = Page.Launch;
    private static Page _optionsBack = Page.Main;

    /// <summary>Page où ramène « Retour ».</summary>
    private static Page Parent(Page page) => page switch
    {
        Page.QuickFlight or Page.Multiplayer or Page.Tutorials => Page.Play,
        Page.Saves or Page.Journal or Page.Logbook => Page.Archives,
        Page.Main or Page.Editor => Page.Launch,
        Page.Options => _optionsBack,
        _ => Page.Main,
    };

    /// <summary>Ouvre la page Options (mise au point : APOAPSIS_VUE=options).</summary>
    public static void ShowOptions() => _page = Page.Options;

    /// <summary>Ouvre la page Sauvegardes (mise au point : APOAPSIS_VUE=sauvegardes).</summary>
    public static void ShowSaves() => _page = Page.Saves;

    /// <summary>Ouvre la page Journal de bord (mise au point : APOAPSIS_VUE=journal).</summary>
    public static void ShowJournal() => _page = Page.Journal;

    /// <summary>Ouvre un sous-menu (mise au point : APOAPSIS_VUE=jouer|construire).</summary>
    public static void ShowSubmenu(string name) => _page = name switch
    {
        "construire" => Page.Build,
        "editeur" => Page.Editor,
        _ => Page.Play,
    };

    /// <summary>Retour au menu de l'éditeur (depuis un outil de l'éditeur).</summary>
    public static void ShowEditor(Apoapsis.Game.Game game)
    {
        _page = Page.Editor;
        game.View = ViewMode.Menu;
    }
    private static string _craftId = "aurore";

    /// <summary>Un vol est en cours (lancé ou chargé) : « Reprendre » est proposé.</summary>
    public static bool FlightStarted;

    private static readonly ImColor8 Accent = new(110, 170, 255, 255);

    private static int _lastFrame = -10;

    public static void Build(Apoapsis.Game.Game game, Renderer renderer, FlightAudio audio)
    {
        // Menu ouvert depuis une partie en cours (Échap) : l'accueil du jeu, pas le choix de départ.
        var frame = ImGui.GetFrameCount();
        if (frame != _lastFrame + 1 && FlightStarted && _page == Page.Launch)
            _page = Page.Main;
        _lastFrame = frame;
        var display = ImGui.GetIO().DisplaySize;
        ImGui.SetNextWindowPos(new float2(0f, 0f), ImGuiCond.Always);
        ImGui.SetNextWindowSize(display, ImGuiCond.Always);
        const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoSavedSettings
                                       | ImGuiWindowFlags.NoBringToFrontOnFocus | ImGuiWindowFlags.NoMove;
        if (!ImGui.Begin("##menu"u8, flags))
        {
            ImGui.End();
            return;
        }

        var dl = ImGui.GetWindowDrawList();
        var panel = Math.Clamp(display.X * 0.34f, 340f, 560f);

        // Voile sombre à gauche, en dégradé horizontal, pour la lisibilité.
        var dark = new ImColor8(4, 8, 16, 215);
        var clear = new ImColor8(4, 8, 16, 0);
        dl.AddRectFilled(new float2(0f, 0f), new float2(panel * 0.55f, display.Y), dark);
        dl.AddRectFilledMultiColor(new float2(panel * 0.55f, 0f), new float2(panel * 1.25f, display.Y), dark, clear, clear, dark);

        // Titre.
        var left = 56f;
        var top = display.Y * 0.14f;
        dl.AddText(ImGui.GetFont(), 76f, new float2(left, top), new ImColor8(240, 244, 250, 255), "APOAPSIS"u8);
        dl.AddLine(new float2(left, top + 92f), new float2(left + 300f, top + 92f), Accent, 2f);
        dl.AddText(ImGui.GetFont(), 20f, new float2(left, top + 104f), new ImColor8(170, 185, 205, 255),
            "Le vrai système solaire, de la rampe à la Lune"u8);

        ImGui.SetCursorPos(new float2(left, top + 160f));
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 6f);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(10f, 12f));
        ImGui.BeginGroup();
        switch (_page)
        {
            case Page.Launch:
                LaunchPage(game, renderer, left);
                break;
            case Page.Main:
                MainPage(game, renderer, left);
                break;
            case Page.Editor:
                EditorPage(game, renderer);
                break;
            case Page.Play:
                PlayPage(game);
                break;
            case Page.Build:
                BuildPage(game);
                break;
            case Page.Archives:
                ArchivesPage(game);
                break;
            case Page.QuickFlight:
                QuickFlightPage(game, left);
                break;
            case Page.Options:
                OptionsPage(game, audio, left);
                break;
            case Page.Tutorials:
                if (TutorialUi.MenuPage(game, left))
                {
                    FlightStarted = true;
                    _page = Page.Main;
                }
                if (Big("Retour"))
                    _page = Parent(_page);
                break;
            case Page.Saves:
                SavesPage(game, left);
                break;
            case Page.Journal:
                JournalPage(game, left);
                break;
            case Page.Logbook:
                LogbookPage(left);
                break;
            case Page.Multiplayer:
                MultiplayerUi.MenuPage(game, left);
                if (Big("Retour"))
                    _page = Parent(_page);
                break;
        }
        ImGui.EndGroup();
        ImGui.PopStyleVar(2);

        dl.AddText(new float2(left, display.Y - 34f), new ImColor8(120, 130, 145, 255),
            "Apoapsis (BRUTAL)  -  Échap : menu   B : atelier   M : carte   F5/F9 : sauvegarde rapide"u8);
        ImGui.End();
    }

    /// <summary>
    /// Données du jeu absentes (version sans données) : téléchargement du paquet partagé,
    /// avec sa progression, puis relance du jeu pour les charger.
    /// </summary>
    private static void DataPackBanner(Renderer renderer, float left)
    {
        if (DataPack.Installed && !DataPack.Done)
            return;
        ImGui.SetCursorPosX(left);
        ImGui.BeginGroup();
        ImGui.PushTextWrapPos(left + 330f);
        if (DataPack.Done)
        {
            Safe.TextColored(new float4(0.5f, 1f, 0.6f, 1f), "Données installées."u8);
            if (Big("Relancer le jeu"))
            {
                System.Diagnostics.Process.Start(Environment.ProcessPath!);
                renderer.RequestClose();
            }
        }
        else if (DataPack.Busy)
        {
            var total = Math.Max(DataPack.Total, 1);
            Safe.TextWrapped($"Téléchargement des données : {DataPack.Received / 1e6:0} / {DataPack.Total / 1e6:0} Mo");
            ImGui.ProgressBar((float)(DataPack.Received / (double)total), new float2(330f, 0f));
        }
        else
        {
            Safe.TextColored(new float4(1f, 0.85f, 0.4f, 1f), DataPack.Outdated
                ? "Les données du jeu ont changé : relief, textures et modèles 3D à mettre à jour."
                : "Données du jeu absentes : sans elles, pas de relief réel, de textures, de modèles 3D ni d'éphémérides NASA.");
            if (DataPack.Error is { } error)
                Safe.TextColored(new float4(1f, 0.4f, 0.35f, 1f), $"Échec : {error}");
            if (Big("Télécharger les données (env. 365 Mo)"))
                DataPack.StartDownload();
        }
        ImGui.PopTextWrapPos();
        ImGui.EndGroup();
    }

    private static bool Big(string label)
    {
        ImGui.SetCursorPosX(56f);
        // Fenêtre basse : boutons moins hauts, pour que tout le menu tienne au-dessus du pied de page.
        return ImGui.Button(label, new float2(330f, ImGui.GetIO().DisplaySize.Y < 1200f ? 34f : 46f));
    }

    /// <summary>Titre d'un sous-menu, au-dessus de ses boutons.</summary>
    private static void Heading(string title)
    {
        ImGui.SetCursorPosX(56f);
        Safe.TextColored(new float4(0.43f, 0.67f, 1f, 1f), title);
    }

    private static void MainPage(Apoapsis.Game.Game game, Renderer renderer, float left)
    {
        DataPackBanner(renderer, left);

        if (FlightStarted && Big("Reprendre le vol"))
            game.View = ViewMode.Flight;
        Continue(game);
        if (Big("Jouer"))
            _page = Page.Play;
        if (Big("Construire"))
            _page = Page.Build;
        if (Big("Sauvegardes et journal"))
            _page = Page.Archives;
        if (Big("Options"))
            (_page, _optionsBack) = (Page.Options, Page.Main);
        if (Big("Jeu ou éditeur"))
            _page = Page.Launch;
        if (Big("Quitter"))
            renderer.RequestClose();
    }

    /// <summary>
    /// « Continuer » : la dernière sauvegarde (rapide, automatique ou nommée), tant qu'on n'a rien lancé ;
    /// sa vignette et son résumé dessous (vaisseau, astre, mode).
    /// </summary>
    private static void Continue(Apoapsis.Game.Game game)
    {
        if (FlightStarted || game.Session is { IsHost: false } || Apoapsis.Game.Game.Slots().FirstOrDefault() is not { Path: { } last } slot)
            return;
        if (Big($"Continuer : {slot.Name}") && game.Load(last))
        {
            FlightStarted = true;
            game.View = ViewMode.Flight;
        }
        ImGui.SetCursorPosX(64f);
        UiImages.Thumbnail(last, 314f);
        if (Apoapsis.Game.Game.Summary(last) is { } s)
            Note($"{s.Vessel}, {game.System.GetBody(s.Body)?.Name ?? s.Body}, {(s.Career ? "carrière" : "bac à sable")}, enregistrée le {slot.Written:dd/MM à HH:mm}.");
    }

    /// <summary>Au lancement : le jeu ou l'éditeur (pièces, moteurs, postes de pilotage).</summary>
    private static void LaunchPage(Apoapsis.Game.Game game, Renderer renderer, float left)
    {
        DataPackBanner(renderer, left);
        Continue(game);
        if (Big("Jeu"))
            _page = Page.Main;
        Note("Carrière, vol rapide, centre spatial, tutoriels, multijoueur.");
        if (Big("Éditeur"))
            _page = Page.Editor;
        Note("Tes propres pièces : capsules, cockpits d'avion, réservoirs, moteurs.");
        if (Big("Options"))
            (_page, _optionsBack) = (Page.Options, Page.Launch);
        if (Big("Quitter"))
            renderer.RequestClose();
    }

    /// <summary>Ligne d'explication sous un bouton.</summary>
    private static void Note(string text)
    {
        ImGui.SetCursorPosX(64f);
        Safe.TextColored(new float4(0.62f, 0.68f, 0.76f, 1f), text);
    }

    /// <summary>Éditeur : outils de création de pièces (les suivants arrivent au fil des phases).</summary>
    private static void EditorPage(Apoapsis.Game.Game game, Renderer renderer)
    {
        Heading("Éditeur");
        if (Big("Éditeur de pièces"))
            PartEditor.Show(game, engines: false);
        Note("Capsules, cockpits d'avion, réservoirs, structures ; postes de pilotage.");
        if (Big("Éditeur de moteurs"))
            PartEditor.Show(game, engines: true);
        Note("Plaque de poussée, nombre de moteurs, tuyères, ergols, cardan.");
        if (Big("Retour"))
            _page = Page.Launch;
    }

    /// <summary>Nouvelle partie : l'atelier d'assemblage, au centre du site choisi.</summary>
    private static void OpenVab(Apoapsis.Game.Game game)
    {
        var vab = EditorUi.Vab(game);
        vab.Craft.Mode = "";
        vab.Frame();
        game.Site ??= LaunchSite.Find("canaveral");
        game.View = ViewMode.Vab;
        _page = Page.Main;
    }

    private static Apoapsis.Game.Difficulty _difficulty = Apoapsis.Game.Difficulty.Normal;

    /// <summary>Jouer : bac à sable ou carrière, vol rapide, centre spatial, centre de mission, tutoriels, multijoueur.</summary>
    private static void PlayPage(Apoapsis.Game.Game game)
    {
        Heading("Jouer");
        Safe.TextDisabled($"Partie en cours : {game.ModeName}");
        // Deux types de partie : bac à sable (tout libre et gratuit) ou carrière (crédits, contrats, recherche, matériaux).
        if (Big("Nouvelle partie bac à sable"))
        {
            game.StartSandbox();
            OpenVab(game);
        }
        Safe.TextDisabled("    Toutes les pièces, aucun coût de lancement ; colonies gratuites ou non (triche à cocher)."u8);
        if (!game.Career)
            ColonyUi.Cheats(game, "    ");
        if (Big("Nouvelle carrière"))
        {
            game.StartCareer(_difficulty);
            OpenVab(game);
        }
        Safe.TextDisabled("    Crédits des contrats, pièces à débloquer, recherche, constructions payées en matériaux."u8);
        Safe.TextDisabled("    Salaires des colons, entretien des gares, prêts ; but : une colonie autonome."u8);
        // Difficulté de la carrière et site de départ (les deux types de partie).
        ImGui.SetNextItemWidth(200f);
        string[] levels = ["Facile (150 000 cr, prix -25 %)", "Normale (100 000 cr)", "Difficile (60 000 cr, pannes x2)"];
        if (ImGui.BeginCombo("    Difficulté de la carrière"u8, levels[(int)_difficulty]))
        {
            for (var i = 0; i < levels.Length; i++)
                if (ImGui.Selectable(levels[i], i == (int)_difficulty))
                    _difficulty = (Apoapsis.Game.Difficulty)i;
            ImGui.EndCombo();
        }
        ImGui.SetNextItemWidth(320f);
        var site = Math.Max(Array.IndexOf(LaunchSite.All, game.Site ?? LaunchSite.Find("canaveral")), 0);
        if (ImGui.BeginCombo("    Site de départ"u8, LaunchSite.All[site].Name))
        {
            for (var i = 0; i < LaunchSite.All.Length; i++)
                if (ImGui.Selectable(LaunchSite.All[i].Name, i == site))
                    game.Site = LaunchSite.All[i];
            ImGui.EndCombo();
        }
        if (Big("Vol rapide"))
            _page = Page.QuickFlight;

        // Centre spatial d'un seul tenant (projet space_center) : visite à pied depuis le hall.
        if (Apoapsis.Game.Models.ModelLibrary.PathOf($"{SpaceCenter.Folder}/centre_principal/center.json") is not null
            && Big("Visiter le centre spatial"))
        {
            if (game.VisitCenter())
            {
                FlightStarted = true;
                game.View = ViewMode.Flight;
                _page = Page.Main;
            }
        }
        if (Big("Centre de mission"))
        {
            FlightStarted = true;
            EditorUi.OpenMissionControl(game);
            _page = Page.Main;
        }
        if (Big("Tutoriels"))
            _page = Page.Tutorials;
        if (Big(game.Session is null ? "Multijoueur" : $"Multijoueur ({game.Session.Players.Count} joueurs)"))
            _page = Page.Multiplayer;
        if (Big("Retour"))
            _page = Page.Main;
    }

    /// <summary>Construire : fusées (VAB) et avions (hangar).</summary>
    private static void BuildPage(Apoapsis.Game.Game game)
    {
        Heading("Construire");
        if (Big("Assembler une fusée (VAB)"))
        {
            var vab = EditorUi.Vab(game);
            if (vab.Hangar)
                vab.Craft.Mode = "";
            vab.Frame();
            game.View = ViewMode.Vab;
            _page = Page.Main;
        }

        if (Big("Construire un avion (hangar)"))
        {
            var vab = EditorUi.Vab(game);
            if (!vab.Hangar)
            {
                if (Craft.Catalog().FirstOrDefault(c => c.Id == "faucon").Craft is { } faucon)
                    vab.Craft.Load(faucon);
                vab.Craft.Mode = "hangar";
            }
            vab.Frame();
            game.Site ??= LaunchSite.Find("kourou");
            game.View = ViewMode.Vab;
            _page = Page.Main;
        }
        if (Big("Retour"))
            _page = Page.Main;
    }

    /// <summary>Sauvegardes et journal : sauvegarde rapide, sauvegardes nommées et vols enregistrés, journal de bord.</summary>
    private static void ArchivesPage(Apoapsis.Game.Game game)
    {
        Heading("Sauvegardes et journal");
        if (File.Exists(Apoapsis.Game.Game.QuickSavePath) && Big("Charger la sauvegarde rapide"))
        {
            if (game.Load(Apoapsis.Game.Game.QuickSavePath))
            {
                FlightStarted = true;
                game.View = ViewMode.Flight;
                _page = Page.Main;
            }
        }
        if (Big("Sauvegardes"))
            _page = Page.Saves;
        if (Big("Journal de bord"))
            _page = Page.Journal;
        if (Big("Carnet de vol (missions accomplies)"))
            _page = Page.Logbook;
        if (Big("Retour"))
            _page = Page.Main;
    }

    /// <summary>Carnet de vol : missions guidées accomplies, la plus récente en haut, avec leur récapitulatif.</summary>
    private static void LogbookPage(float left)
    {
        ImGui.SetCursorPosX(left);
        Safe.TextColored(new float4(0.45f, 0.67f, 1f, 1f), "CARNET DE VOL"u8);
        ImGui.SetCursorPosX(left);
        if (ImGui.BeginChild("##carnet"u8, new float2(520f, ImGui.GetIO().DisplaySize.Y * 0.55f), ImGuiChildFlags.Borders))
        {
            var entries = Apoapsis.Game.MissionLog.Load();
            if (entries.Count == 0)
                Safe.TextDisabled("Aucune mission guidée menée au bout pour l'instant (tutoriels Apollo 11, STS, Friendship 7, Gemini 12…)."u8);
            foreach (var e in Enumerable.Reverse(entries))
            {
                Safe.TextColored(new float4(1f, 0.85f, 0.4f, 1f), $"{e.Date:dd/MM/yyyy HH:mm}  {e.Title}");
                foreach (var line in e.Summary.Split('\n').Skip(1))
                    Safe.TextWrapped("   " + line);
                ImGui.Separator();
            }
        }
        ImGui.EndChild();
        if (Big("Retour"))
            _page = Parent(_page);
    }

    private static string? _journalSaved;

    /// <summary>Journal de bord : état du vol en cours et bilan de carrière, exportable en texte.</summary>
    private static void JournalPage(Apoapsis.Game.Game game, float left)
    {
        ImGui.SetCursorPosX(left);
        Safe.TextColored(new float4(0.45f, 0.67f, 1f, 1f), "JOURNAL DE BORD"u8);

        void Line(string label, string value)
        {
            ImGui.SetCursorPosX(left);
            Safe.TextDisabled(label);
            ImGui.SameLine(270f);
            Safe.TextWrapped(value);
        }

        var v = game.Vessel;
        var elapsed = game.MissionStart >= 0.0 ? game.System.Ut - game.MissionStart : 0.0;
        ImGui.SetCursorPosX(left);
        Safe.TextColored(new float4(0.45f, 0.67f, 1f, 1f), "VOL"u8);
        Line("Vaisseau", v.Name);
        Line("Corps", v.RefBody.Name);
        Line("Étage", $"{Math.Max(v.CurrentStage, 0)} / {v.MaxStage}");
        Line("Pièces", v.Parts.Count.ToString());
        Line("Masse", $"{v.Mass / 1000.0:0.0} t");
        Line("Équipage", $"{v.Parts.Sum(p => p.Crew)} / {v.Parts.Sum(p => p.CrewCapacity)}");
        Line("Temps de vol", TimeSpan.FromSeconds(elapsed).ToString(@"d\.hh\:mm\:ss"));
        Line("Altitude max", $"{game.MaxAltitude / 1000.0:0.0} km");
        Line("Vitesse max", $"{game.MaxSpeed:0} m/s");

        ImGui.SetCursorPosX(left);
        Safe.TextColored(new float4(0.45f, 0.67f, 1f, 1f), "CARRIÈRE"u8);
        Line("Crédits", $"{game.Missions.Funds:N0}");
        Line("Science", $"{game.Missions.Science:0.#} points");
        Line("Contrats", $"{game.Missions.Done.Count} / {Apoapsis.Game.Missions.All.Length}");
        Line("Corps visités", game.Missions.CrewedVisits.Count.ToString());
        Line("Drapeaux plantés", game.Missions.Flags.Count.ToString());
        Line("Échantillons", game.Missions.Samples.Count.ToString());
        Line("Mesures faites", game.Missions.ScienceDone.Count.ToString());

        ImGui.SetCursorPosX(left);
        if (ImGui.Button("Enregistrer le journal"u8, new float2(230f, 0f)))
        {
            try
            {
                Directory.CreateDirectory(Apoapsis.Game.Game.SaveDir);
                var path = Path.Combine(Apoapsis.Game.Game.SaveDir, $"journal-{DateTime.Now:yyyy-MM-dd-HH-mm}.txt");
                File.WriteAllText(path, Journal(game));
                _journalSaved = path;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _journalSaved = $"échec : {e.Message}";
            }
        }
        if (_journalSaved is { } saved)
        {
            ImGui.SetCursorPosX(left);
            Safe.TextDisabled(saved);
        }

        if (Big("Retour"))
            _page = Parent(_page);
    }

    /// <summary>Texte du journal (export).</summary>
    private static string Journal(Apoapsis.Game.Game game)
    {
        var v = game.Vessel;
        var elapsed = game.MissionStart >= 0.0 ? game.System.Ut - game.MissionStart : 0.0;
        var flight = TimeSpan.FromSeconds(elapsed).ToString(@"d\.hh\:mm\:ss");
        var lines = new List<string>
        {
            "APOAPSIS — journal de bord",
            $"Écrit le {DateTime.Now:yyyy-MM-dd HH:mm}",
            "",
            $"[vol] {v.Name} autour de {v.RefBody.Name}",
            $"pièces {v.Parts.Count}, masse {v.Mass / 1000.0:0.0} t, équipage {v.Parts.Sum(p => p.Crew)}",
            $"temps de vol {flight}",
            $"altitude max {game.MaxAltitude / 1000.0:0.0} km, vitesse max {game.MaxSpeed:0} m/s",
            "",
            $"[carrière] crédits {game.Missions.Funds:N0}, science {game.Missions.Science:0.#}",
            $"contrats {game.Missions.Done.Count}/{Apoapsis.Game.Missions.All.Length}, corps visités {game.Missions.CrewedVisits.Count}",
            $"drapeaux {game.Missions.Flags.Count}, échantillons {game.Missions.Samples.Count}, mesures {game.Missions.ScienceDone.Count}",
            "",
        };
        return string.Join(Environment.NewLine, lines);
    }

    private static readonly ImInputString SaveName = new(48);
    private static string? _deleteArmed;

    /// <summary>Sauvegardes nommées (enregistrer le vol en cours, charger, supprimer) et retours en arrière.</summary>
    private static void SavesPage(Apoapsis.Game.Game game, float left)
    {
        ImGui.SetCursorPosX(left);
        Safe.TextColored(new float4(0.45f, 0.67f, 1f, 1f), "SAUVEGARDES"u8);

        if (FlightStarted && game.Session is null)
        {
            ImGui.SetCursorPosX(left);
            ImGui.SetNextItemWidth(230f);
            if (ImGui.InputTextWithHint("##nom"u8, "Nom de la sauvegarde"u8, SaveName.Buffer, ImGuiInputTextFlags.None))
                SaveName.EvaluateLength();
            ImGui.SameLine();
            var name = System.Text.Encoding.UTF8.GetString(SaveName.ValueSpan).Trim();
            if (ImGui.Button("Enregistrer"u8, new float2(92f, 0f)))
                game.Save(Apoapsis.Game.Game.SlotPath(name.Length > 0 ? name : $"{game.Vessel.Name} {DateTime.Now:yyyy-MM-dd HH-mm}"));

            // Atelier sans rien perdre : la partie continue (vaisseaux en vol, colonies, voies, trains).
            ImGui.SetCursorPosX(left);
            if (ImGui.Button("Aller à l'atelier (la partie continue)"u8, new float2(330f, 0f)))
                game.View = ViewMode.Vab;
            // Retours en arrière : état gardé au lancement ; tout ce qui a été fait depuis est perdu.
            if (game.LaunchState is not null)
            {
                ImGui.SetCursorPosX(left);
                if (ImGui.Button("Annuler le vol : revenir au lancement"u8, new float2(330f, 0f)) && game.RevertToLaunch())
                    game.View = ViewMode.Flight;
                if (ImGui.IsItemHovered())
                    Safe.SetTooltip("Recharge l'état du dernier lancement : ce qui a été fait depuis est perdu."u8);
                ImGui.SetCursorPosX(left);
                if (ImGui.Button("Annuler le vol : revenir à l'atelier"u8, new float2(330f, 0f)) && game.RevertToEditor())
                    EditorUi.ReloadVab(game);
                if (ImGui.IsItemHovered())
                    Safe.SetTooltip("Recharge l'état du dernier lancement et rembourse le vaisseau : ce qui a été fait depuis est perdu."u8);
            }
        }

        var listHeight = Math.Max((ImGui.GetIO().DisplaySize.Y - ImGui.GetCursorPosY() - 230f) / 2f, 110f);
        ImGui.SetCursorPosX(left);
        if (ImGui.BeginChild("##sauvegardes"u8, new float2(420f, listHeight), ImGuiChildFlags.Borders))
        {
            var slots = Apoapsis.Game.Game.Slots();
            if (slots.Count == 0)
                Safe.TextDisabled("Aucune sauvegarde (F5 en vol : sauvegarde rapide)."u8);
            foreach (var (name, path, written) in slots)
            {
                Safe.TextWrapped(name);
                if (ImGui.IsItemHovered() && Apoapsis.Game.Game.Summary(path) is { } summary)
                {
                    // Vignette (image de la partie au moment de sauvegarder) et résumé.
                    ImGui.BeginTooltip();
                    UiImages.Thumbnail(path, 320f);
                    Safe.TextWrapped($"{summary.Vessel} ({game.System.GetBody(summary.Body)?.Name ?? summary.Body})\n"
                                     + $"date du jeu : {summary.GameDate:dd/MM/yyyy HH:mm} UTC\n"
                                     + $"{(summary.Career ? "carrière" : "bac à sable")}, {summary.Vessels} autre(s) vaisseau(x), {summary.Trains} train(s)");
                    ImGui.EndTooltip();
                }
                ImGui.SameLine(170f);
                Safe.TextDisabled($"{written:dd/MM HH:mm}");
                ImGui.SameLine(275f);
                if (game.Session is not { IsHost: false } && ImGui.SmallButton($"Charger##{path}") && game.Load(path))
                {
                    FlightStarted = true;
                    game.View = ViewMode.Flight;
                }
                Flow.Next(_deleteArmed == path ? $"Sûr ?##{path}" : $"Suppr.##{path}");
                if (ImGui.SmallButton(_deleteArmed == path ? $"Sûr ?##{path}" : $"Suppr.##{path}"))
                {
                    if (_deleteArmed == path)
                    {
                        File.Delete(path);
                        _deleteArmed = null;
                    }
                    else
                        _deleteArmed = path;
                }
            }
        }
        ImGui.EndChild();

        // Vols enregistrés : garder le vol en cours, rejouer, supprimer.
        ImGui.SetCursorPosX(left);
        Safe.TextColored(new float4(0.45f, 0.67f, 1f, 1f), "VOLS ENREGISTRÉS"u8);
        if (FlightStarted && game.Replay is null && game.Recorder.Duration > 1.0)
        {
            Flow.Next($"Garder le vol en cours ({TimeSpan.FromSeconds(game.Recorder.Duration):h\\:mm\\:ss})");
            if (ImGui.SmallButton($"Garder le vol en cours ({TimeSpan.FromSeconds(game.Recorder.Duration):h\\:mm\\:ss})"))
            {
                var name = System.Text.Encoding.UTF8.GetString(SaveName.ValueSpan).Trim();
                game.KeepFlight(name.Length > 0 ? name : $"{game.Recorder.Name} {DateTime.Now:yyyy-MM-dd HH-mm}");
            }
        }
        ImGui.SetCursorPosX(left);
        if (ImGui.BeginChild("##vols"u8, new float2(420f, listHeight), ImGuiChildFlags.Borders))
        {
            var flights = FlightRecorder.Saved();
            if (flights.Count == 0)
                Safe.TextDisabled("Aucun vol gardé (le précédent l'est au lancement suivant)."u8);
            foreach (var (name, path, written) in flights)
            {
                Safe.TextWrapped(name);
                ImGui.SameLine(170f);
                Safe.TextDisabled($"{written:dd/MM HH:mm}");
                ImGui.SameLine(275f);
                if (game.Session is null && ImGui.SmallButton($"Rejouer##{path}") && FlightRecorder.Load(path) is { } flight && game.StartReplay(flight))
                    FlightStarted = true;
                Flow.Next(_deleteArmed == path ? $"Sûr ?##{path}" : $"Suppr.##{path}");
                if (ImGui.SmallButton(_deleteArmed == path ? $"Sûr ?##{path}" : $"Suppr.##{path}"))
                {
                    if (_deleteArmed == path)
                    {
                        File.Delete(path);
                        _deleteArmed = null;
                    }
                    else
                        _deleteArmed = path;
                }
            }
        }
        ImGui.EndChild();
        if (Big("Retour"))
            _page = Parent(_page);
    }

    private static void QuickFlightPage(Apoapsis.Game.Game game, float left)
    {
        ImGui.SetCursorPosX(left);
        Safe.TextColored(new float4(0.45f, 0.67f, 1f, 1f), "VOL RAPIDE"u8);

        ImGui.SetCursorPosX(left);
        Safe.TextWrapped("Vaisseau"u8);
        ImGui.SetCursorPosX(left);
        if (ImGui.BeginListBox("##vaisseaux"u8, new float2(330f, 230f)))
        {
            foreach (var (id, craft, source) in Craft.Catalog())
            {
                var tag = craft.Editor == "hangar" ? "  [avion]" : "";
                if (ImGui.Selectable($"{craft.Name}{tag}{(source != "fourni" ? "  *" : "")}##{id}", _craftId == id))
                    _craftId = id;
                if (ImGui.IsItemHovered() && craft.Description.Length > 0)
                    Safe.SetTooltip(craft.Description);
            }
            ImGui.EndListBox();
        }

        ImGui.SetCursorPosX(left);
        Safe.TextWrapped("Départ"u8);
        ImGui.SetCursorPosX(left);
        ImGui.SetNextItemWidth(330f);
        var current = game.Site?.Name ?? "Orbite basse (200 km)";
        if (ImGui.BeginCombo("##depart"u8, current))
        {
            if (ImGui.Selectable("Orbite basse (200 km)"u8, game.Site is null))
                game.Site = null;
            foreach (var site in LaunchSite.All)
                if (ImGui.Selectable(site.Name, game.Site == site))
                    game.Site = site;
            ImGui.EndCombo();
        }

        var plane = Craft.Catalog().FirstOrDefault(c => c.Id == _craftId).Craft?.Editor == "hangar";
        if (plane && game.Site is null)
        {
            ImGui.SetCursorPosX(left);
            Safe.TextDisabled("Un avion part d'une piste : Kourou par défaut."u8);
        }

        if (Big(plane ? "Rouler jusqu'à la piste" : "Lancer"))
        {
            if (plane)
                game.Site ??= LaunchSite.Find("kourou");
            if (game.Launch(_craftId))
            {
                FlightStarted = true;
                game.View = ViewMode.Flight;
                _page = Page.Main;
            }
        }
        if (Big("Retour"))
            _page = Parent(_page);
    }

    private static void OptionsPage(Apoapsis.Game.Game game, FlightAudio audio, float left)
    {
        ImGui.SetCursorPosX(left);
        Safe.TextColored(new float4(0.45f, 0.67f, 1f, 1f), "OPTIONS"u8);
        ImGui.SetCursorPosX(left);
        if (!ImGui.BeginTabBar("##options"u8))
        {
            if (Big("Retour"))
                _page = Page.Main;
            return;
        }
        if (ImGui.BeginTabItem("Son"u8))
        {
            SoundOptions(audio, left);
            ImGui.EndTabItem();
        }
        if (ImGui.BeginTabItem("Affichage"u8))
        {
            DisplayOptions(game, left);
            ImGui.EndTabItem();
        }
        if (ImGui.BeginTabItem("Commandes"u8))
        {
            ControlOptions(left);
            ImGui.EndTabItem();
        }
        ImGui.EndTabBar();
        if (Big("Retour"))
            _page = Page.Main;
    }

    private static void SoundOptions(FlightAudio audio, float left)
    {
        ImGui.SetCursorPosX(left);
        var volume = (float)audio.Volume;
        ImGui.SetNextItemWidth(330f);
        if (ImGui.SliderFloat("Volume"u8, ref volume, 0f, 1f, "%.2f"u8))
            audio.Volume = volume;
        if (ImGui.IsItemDeactivatedAfterEdit())
            audio.SaveSettings();

        ImGui.SetCursorPosX(left);
        var music = (float)audio.MusicVolume;
        ImGui.SetNextItemWidth(330f);
        if (ImGui.SliderFloat("Musique"u8, ref music, 0f, 1f, "%.2f"u8))
            audio.MusicVolume = music;
        if (ImGui.IsItemDeactivatedAfterEdit())
            audio.SaveSettings();

    }

    private static void DisplayOptions(Apoapsis.Game.Game game, float left)
    {
        // Affichage : taille de la fenêtre au prochain démarrage.
        ImGui.SetCursorPosX(left);
        Safe.TextWrapped($"Taille de la fenêtre : {DisplaySettings.Width} × {DisplaySettings.Height}");
        ImGui.SetCursorPosX(left);
        foreach (var (resX, resY) in DisplaySettings.Presets)
        {
            if (ImGui.Button($"{resX} × {resY}##res{resX}", new float2(150f, 0f)))
            {
                DisplaySettings.Width = resX;
                DisplaySettings.Height = resY;
                DisplaySettings.Save();
            }
            ImGui.SameLine();
        }
        ImGui.NewLine();
        ImGui.SetCursorPosX(left);
        Safe.TextDisabled("Taille appliquée au prochain démarrage."u8);
        ImGui.Spacing();
        ImGui.SetCursorPosX(left);
        Safe.TextWrapped("Qualité :"u8);
        for (var q = 0; q < DisplaySettings.QualityNames.Length; q++)
        {
            Flow.Next($"{DisplaySettings.QualityNames[q]}##qualite{q}", box: true);
            if (ImGui.RadioButton($"{DisplaySettings.QualityNames[q]}##qualite{q}", DisplaySettings.Quality == q))
            {
                DisplaySettings.Quality = q;
                DisplaySettings.Auto = false;
                DisplaySettings.ApplyQuality();
                DisplaySettings.Save();
            }
        }
        ImGui.SameLine();
        Safe.TextDisabled("(relief : tout de suite ; ombres : au prochain démarrage)"u8);
        ImGui.SetCursorPosX(left);
        Safe.TextWrapped("Taille de l'interface :"u8);
        foreach (var scale in DisplaySettings.UiScales)
        {
            var label = scale == 0 ? "Automatique##ui0" : $"{scale} %##ui{scale}";
            Flow.Next(label, box: true);
            if (ImGui.RadioButton(label, DisplaySettings.UiScale == scale))
            {
                DisplaySettings.UiScale = scale;
                DisplaySettings.Save();
            }
        }
        ImGui.SetCursorPosX(left);
        Safe.TextWrapped("Résolution du rendu :"u8);
        foreach (var percent in DisplaySettings.RenderPercents)
        {
            Flow.Next($"{percent} %##rendu{percent}", box: true);
            if (ImGui.RadioButton($"{percent} %##rendu{percent}", DisplaySettings.RenderPercent == percent))
            {
                DisplaySettings.RenderPercent = percent;
                DisplaySettings.Auto = false;
                DisplaySettings.ApplyQuality();
                DisplaySettings.Save();
            }
        }
        ImGui.SameLine();
        Safe.TextDisabled(DisplaySettings.Auto
            ? "(réglage automatique selon la carte graphique ; choisir ici le fige)"u8
            : "(75 % ou 50 % : bien plus fluide sur une petite carte graphique)"u8);
        ImGui.SetCursorPosX(left);
        var shadows = DisplaySettings.Shadows;
        if (ImGui.Checkbox("Ombres projetées (coûteuses sur petite carte)"u8, ref shadows))
        {
            DisplaySettings.Shadows = shadows;
            game.Shadows = shadows;
            DisplaySettings.Save();
        }

        ImGui.SetCursorPosX(left);
        var mfd = MfdUi.Open;
        if (ImGui.Checkbox("Écrans multifonctions (F2)"u8, ref mfd))
            MfdUi.Open = mfd;

    }

    private static void ControlOptions(float left)
    {
        // Touches : clic sur une touche, puis appui sur la nouvelle (Échap annule).
        ImGui.SetCursorPosX(left);
        var height = Math.Max(ImGui.GetIO().DisplaySize.Y - ImGui.GetCursorPosY() - 290f, 140f);
        if (ImGui.BeginChild("##touches"u8, new float2(420f, height), ImGuiChildFlags.Borders))
        {
            foreach (var (command, label) in Controls.All)
            {
                Safe.TextWrapped(label);
                ImGui.SameLine(220f);
                var text = Controls.Listening == command ? "appuie sur une touche..." : Controls.Name(Controls.KeyOf(command));
                if (ImGui.Button($"{text}##{command}", new float2(170f, 0f)))
                    Controls.Listening = command;
            }
        }
        ImGui.EndChild();
        ImGui.SetCursorPosX(left);
        if (ImGui.Button("Touches par défaut"u8))
        {
            Controls.ResetAll();
            Controls.Save();
        }
        ImGui.SameLine();
        Safe.TextDisabled("Une touche déjà prise échange sa place."u8);

        // Manette : appareil détecté, tangage inversé.
        Gamepad.Read();
        ImGui.SetCursorPosX(left);
        if (Gamepad.Name is { } pad)
            Safe.TextColored(new float4(0.5f, 1f, 0.6f, 1f), $"Manette : {pad}{(Gamepad.IsGamepad ? "" : " (joystick)")}");
        else
            Safe.TextDisabled("Manette : aucune (branche-la, elle est prise en compte tout de suite)"u8);
        ImGui.SetCursorPosX(left);
        if (ImGui.Checkbox("Tangage inversé (stick vers soi = piquer)"u8, ref Gamepad.InvertPitch))
            Controls.Save();
        ImGui.SetCursorPosX(left);
        Safe.TextDisabled("Stick G tangage/lacet, LB/RB roulis, RT/LT gaz, stick D RCS,"u8);
        ImGui.SetCursorPosX(left);
        Safe.TextDisabled("A étage, B SAS, X RCS, Y train, croix accéléré / pro / rétro."u8);
    }

    /// <summary>
    /// Caméra du fond : en orbite haute côté jour, la Terre en bas à droite avec son
    /// limbe et son atmosphère, qui tourne lentement.
    /// </summary>
    public static void Camera(Apoapsis.Game.Game game, double time, out DVec3 position, out DVec3 forward, out DVec3 up)
    {
        var earth = game.System.GetBody("earth")!;
        var sun = game.System.GetBody("sun")!;
        var ut = game.System.Ut;
        var center = game.System.AbsolutePosition(earth, ut);
        var toSun = (game.System.AbsolutePosition(sun, ut) - center).Normalized();

        // Côté jour, un peu vers le terminateur, en dérive lente.
        var flat = new DVec3(toSun.X, 0.0, toSun.Z).Normalized();
        var yaw = DQuat.FromAxisAngle(DVec3.UnitY, -0.9 + 0.12 * Math.Sin(time * 0.02) + time * 0.004);
        var dir = (yaw.Rotate(flat) + DVec3.UnitY * 0.22).Normalized();
        position = center + dir * (earth.Radius * 1.55);

        var tangent = DVec3.UnitY.Cross(dir).Normalized();
        var look = center + DVec3.UnitY * (earth.Radius * 0.62) + tangent * (earth.Radius * 0.55);
        forward = (look - position).Normalized();
        var right = forward.Cross(DVec3.UnitY).Normalized();
        up = right.Cross(forward);
    }
}
