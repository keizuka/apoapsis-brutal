using Apoapsis.Core;
using Apoapsis.Render;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>
/// UI de l'application : barre de modes (vol / carte / atelier), HUD de vol,
/// vue carte et tableau de bord technique (F1).
/// </summary>
public static class EditorUi
{
    private static VabEditor? _vab;
    private static bool _showDebug = Environment.GetEnvironmentVariable("APOAPSIS_DEBUG") == "1";
    private static float _smoothedFps;

    public static VabEditor Vab(Apoapsis.Game.Game game) => _vab ??= new VabEditor(game);

    /// <summary>Après un retour à l'atelier : le plan lancé revient dans l'éditeur.</summary>
    public static void ReloadVab(Apoapsis.Game.Game game)
    {
        if (game.Craft is not { } craft)
            return;
        var vab = Vab(game);
        vab.Craft.Load(craft);
        vab.Frame();
    }

    public static void ToggleDebug() => _showDebug = !_showDebug;

    /// <summary>Le joueur dans la salle de contrôle de mission.</summary>
    /// <summary>
    /// Centre de mission : la salle vitrée du centre de contrôle du centre spatial, assis au poste
    /// FLIGHT (Game.EnterMissionControl) ; la vue de vol montre alors les consoles du poste.
    /// </summary>
    public static void OpenMissionControl(Apoapsis.Game.Game game)
    {
        if (!game.EnterMissionControl())
            game.Log("Centre de mission indisponible : aucun centre spatial installé (paquet de données)");
    }


    public static void ToggleDsky() => DskyUi.Open = !DskyUi.Open;

    public static void Build(Renderer renderer, Apoapsis.Game.Game game, MapCamera mapCamera, FlightCamera flightCamera)
    {
        var delta = ImGui.GetIO().DeltaTime;
        if (delta > 0f)
            _smoothedFps += (1f / delta - _smoothedFps) * 0.05f;
        if (HudSettings.TopBar || game.View is not (Apoapsis.Game.ViewMode.Flight or Apoapsis.Game.ViewMode.Map))
            BuildTopBar(renderer, game);
        MultiplayerUi.EnterControlWhenWelcomed(game);

        switch (game.View)
        {
            case Apoapsis.Game.ViewMode.Flight:
                // Assis à un pupitre de la salle du centre de contrôle : les consoles de ce poste.
                if (game.CentreSeat is { } centreSeat)
                {
                    if (MissionControlUi.Build(game, centreSeat))
                        game.StandUpFromCentreDesk();
                }
                else
                    FlightUi.Build(game, flightCamera);
                break;

            case Apoapsis.Game.ViewMode.Map:
                BuildMapPanel(game, mapCamera);
                DrawMapLabels(game);
                TransferUi.Build(game);
                break;

            case Apoapsis.Game.ViewMode.Vab:
                TutorialUi.Build(game);
                Vab(game).BuildUi(out var launch);
                if (launch)
                {
                    // Départ d'une colonie à chantier : construit sur place, à ses frais.
                    if (Vab(game).BuildColony is { } colony)
                    {
                        var error = game.BuildAt(colony, Vab(game).Craft.ToCraft());
                        Vab(game).Status = error;
                        if (error.Length == 0)
                            game.View = Apoapsis.Game.ViewMode.Flight;
                    }
                    else
                    {
                        if (game.Launch(Vab(game).Craft.ToCraft(), Vab(game).AlternatePad))
                            game.View = Apoapsis.Game.ViewMode.Flight;
                        else
                            Vab(game).Status = game.FlightLog.Count > 0 ? game.FlightLog[^1].Text : "";
                    }
                    MenuUi.FlightStarted = true;
                }
                break;
        }

        // Notifications : en vol, sur la carte et à l'atelier (pas dans le menu).
        if (game.View is not Apoapsis.Game.ViewMode.Menu && HudSettings.Toasts)
            ToastsUi.Build(game);
        DskyUi.Build(game);
        if (game.View is Apoapsis.Game.ViewMode.Flight or Apoapsis.Game.ViewMode.Map)
            KneeboardUi.Build(game, flightCamera.Cockpit && !game.IsEva && game.View == Apoapsis.Game.ViewMode.Flight);
        MfdUi.Build(game);
        if (game.CentreSeat is not null)
            MultiplayerUi.Build(game);   // chat entre le centre et les équipages
        if (game.View is Apoapsis.Game.ViewMode.Flight or Apoapsis.Game.ViewMode.Map)
        {
            ColonyUi.Build(game);
            SurfaceUi.Build(game);
            StationUi.Build(game);
            RailMapUi.Build(game);
            TrainsUi.Build(game);
            VesselsUi.Build(game);
            StatsUi.Build(game);
            ResearchUi.Build(game);
            TradeUi.Build(game);
            MissionControlUi.Pad(game);
            MissionControlUi.AirGround(game);
            MultiplayerUi.Build(game);
            PilotingUi.Build(game);
            AutopilotUi.Build(game);
            MissionsUi.Build(game);
            ScienceUi.Build(game);
            TutorialUi.Build(game);
            ReplayUi.Build(game);
        }
        if (game.View != Apoapsis.Game.ViewMode.Menu)
            PartMenuUi.Build(game);

        if (HudSettings.Fps)
            DrawFps();
        if (_showDebug)
            BuildDebugWindow(renderer, game, flightCamera);
    }

    // ---------------------------------------------------------------- barre

    /// <summary>Infobulle sur le dernier élément dessiné (aide contextuelle du bandeau).</summary>
    private static void Tip(ReadOnlySpan<byte> text)
    {
        if (ImGui.IsItemHovered())
            Safe.SetTooltip(text);
    }

    private static void BuildTopBar(Renderer renderer, Apoapsis.Game.Game game)
    {
        var display = ImGui.GetIO().DisplaySize;
        ImGui.SetNextWindowPos(new float2(display.X * 0.5f, 8f), ImGuiCond.Always, new float2(0.5f, 0f));
        ImGui.SetNextWindowSize(new float2(0f, 0f), ImGuiCond.Always);
        const ImGuiWindowFlags flags =
            ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove |
            ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoScrollbar;

        if (ImGui.Begin("##topbar"u8, flags))
        {
            ModeButton(game, "Vol"u8, Apoapsis.Game.ViewMode.Flight);
            Tip("Vue de vol : vaisseau, HUD et cockpit (C pour entrer dans l'habitacle)."u8);
            ImGui.SameLine();
            ModeButton(game, "Carte"u8, Apoapsis.Game.ViewMode.Map);
            Tip("Carte du système : orbites, nœuds de manœuvre, fenêtres de tir (M)."u8);
            ImGui.SameLine();
            if (game.CentreSeat is not null)
                ImGui.PushStyleColor(ImGuiCol.Button, new ImColor8(70, 120, 200, 255));
            if (ImGui.Button("Centre"u8))
                OpenMissionControl(game);
            if (game.CentreSeat is not null)
                ImGui.PopStyleColor();
            Tip("Centre de mission : salle de contrôle et suivi des vaisseaux."u8);
            ImGui.SameLine();
            ModeButton(game, "Atelier"u8, Apoapsis.Game.ViewMode.Vab);
            Tip("Atelier : assembler une fusée à partir des pièces du catalogue (B)."u8);
            ImGui.SameLine();
            ModeButton(game, "Menu"u8, Apoapsis.Game.ViewMode.Menu);
            Tip("Menu principal : sauvegardes, tutoriels, options, journal (Échap)."u8);
            ImGui.SameLine();
            if (ImGui.Button("Pilotage"u8))
            {
                PilotingUi.Toggle(PilotingUi.Tab.Vessels);
                if (game.View is not (Apoapsis.Game.ViewMode.Flight or Apoapsis.Game.ViewMode.Map))
                    game.View = Apoapsis.Game.ViewMode.Flight;
            }
            Tip("Vaisseaux (prendre les commandes, viser, récupérer), pilote automatique (F6), contrats (F7), multijoueur (F4)."u8);
            ImGui.SameLine();
            if (ImGui.Button("Surface"u8))
            {
                if (SurfaceUi.Open)
                    SurfaceUi.Open = false;
                else
                    SurfaceUi.Show(SurfaceUi.Tab.Build);
                if (game.View is not (Apoapsis.Game.ViewMode.Flight or Apoapsis.Game.ViewMode.Map))
                    game.View = Apoapsis.Game.ViewMode.Flight;
            }
            Tip("Tout ce qui est au sol (F3) : construire (bac à sable), objets posés, voies, carte du réseau, trains, colonie, statistiques, recherche."u8);

            ImGui.SameLine();
            if (game.Apollo is not null)
            {
                if (ImGui.Button("DSKY"u8))
                    DskyUi.Open = !DskyUi.Open;
                Tip("Ordinateur de guidage Apollo : affichage, touches et procédures en clair."u8);
                ImGui.SameLine();
            }

            ImGui.Text("   "u8);
            ImGui.SameLine();

            if (ImGui.SmallButton("<"u8))
                game.System.WarpIndex = Math.Max(game.System.WarpIndex - 1, 0);
            Tip("Ralentir l'accélération du temps (,)."u8);
            ImGui.SameLine();
            ImGui.Text($"x{game.System.WarpRate():0}");
            ImGui.SameLine();
            if (ImGui.SmallButton(">"u8))
                game.System.WarpIndex = Math.Min(game.System.WarpIndex + 1, SolarSystem.WarpRails.Length - 1);

            ImGui.SameLine();
            ImGui.Text($"   {_smoothedFps:0} FPS   {SolarSystem.UtcDate(game.System.Ut):HH:mm:ss}");
            ImGui.SameLine();
            Safe.TextColored(game.Career ? new float4(1f, 0.82f, 0.4f, 1f) : new float4(0.55f, 0.9f, 0.6f, 1f),
                game.Career ? $"  Carrière {game.Missions.Funds:N0} cr" : "  Bac à sable");
            if (game.Session is { } session)
            {
                ImGui.SameLine();
                if (ImGui.SmallButton($"MJ {session.Players.Count}"))
                    PilotingUi.Toggle(PilotingUi.Tab.Multiplayer);
            }
        }
        ImGui.End();
    }

    private static void ModeButton(Apoapsis.Game.Game game, ImString label, Apoapsis.Game.ViewMode mode)
    {
        var active = game.View == mode;
        if (active)
            ImGui.PushStyleColor(ImGuiCol.Button, new ImColor8(70, 120, 200, 255));

        if (ImGui.Button(label))
            game.View = mode;

        if (active)
            ImGui.PopStyleColor();
    }

    // ------------------------------------------------------------------ carte

    private static void BuildMapPanel(Apoapsis.Game.Game game, MapCamera camera)
    {
        var ut = game.System.Ut;
        var v = game.Vessel;

        ImGui.SetNextWindowSize(new float2(380f, 0f), ImGuiCond.FirstUseEver);
        if (ImGui.Begin("Carte"u8))
        {
            ImGui.Text($"Corps : {v.RefBody.Name}");
            ImGui.Text($"Altitude : {v.Altitude(ut) / 1000.0:0.0} km");
            ImGui.Text($"Vitesse : {v.RelativeVelocity(ut).Length():0} m/s");
            ImGui.Text($"Apoapse : {(v.Apoapsis() - v.RefBody.Radius) / 1000.0:0.0} km");
            ImGui.Text($"Périapse : {(v.Periapsis() - v.RefBody.Radius) / 1000.0:0.0} km");
            ImGui.Text($"Période : {v.Period() / 60.0:0.00} min");

            // Prédictions : plus proche approche de la cible, rencontre de SOI.
            if (game.TargetApproach is { } approach && game.LiveTarget is { } target)
            {
                ImGui.Separator();
                Safe.TextColored(new float4(1f, 0.35f, 0.86f, 1f), $"Cible : {target.Name}");
                ImGui.Text($"Approche min : {Dist(approach.Distance)} dans {Duration(approach.Ut - ut)}");
                ImGui.Text($"Vitesse relative alors : {approach.RelativeSpeed:0.0} m/s");
            }
            if (game.NextEncounter is { } encounter)
            {
                ImGui.Separator();
                Safe.TextColored(new float4(1f, 0.9f, 0.25f, 1f), $"Rencontre : {encounter.Body.Name} dans {Duration(encounter.Ut - ut)}");
                ImGui.Text(encounter.PeriapsisAltitude < 0.0
                    ? $"Trajectoire d'impact ({Dist(encounter.PeriapsisAltitude)})"
                    : $"Périapse prévu : {Dist(encounter.PeriapsisAltitude)}");
            }
            if (game.Maneuvers.Current is { } node)
            {
                ImGui.Separator();
                Safe.TextColored(new float4(0.3f, 0.8f, 1f, 1f), $"Noeud dans {Duration(node.Ut - ut)} : {node.Total:0.0} m/s (MFD MAN pour régler)");
                if (game.NodeEncounter is { } after)
                    Safe.TextColored(new float4(1f, 0.95f, 0.6f, 1f), after.PeriapsisAltitude < 0.0
                        ? $"Après le noeud : {after.Body.Name} dans {Duration(after.Ut - ut)}, impact"
                        : $"Après le noeud : {after.Body.Name} dans {Duration(after.Ut - ut)}, péri {Dist(after.PeriapsisAltitude)}");
                PredictionLines(game, game.NodePrediction.Current, "Après le noeud");
            }
            PredictionLines(game, game.Prediction.Current, "Trajectoire");

            ImGui.Separator();
            ImGui.Checkbox("Réseau (N) : portées, orbite rouge sans liaison"u8, ref game.ShowCommNet);
            if (ImGui.Button("Fenêtres de tir (vers une autre planète)"u8))
                TransferUi.Open = !TransferUi.Open;
            Safe.TextDisabled("Clic gauche sur l'orbite : poser un noeud de manoeuvre."u8);
            ImGui.Text($"Distance caméra : {camera.Distance / 1000.0:0.###} km");
            Safe.TextDisabled("Glisser bouton droit : orbite. Molette : zoom."u8);
            if (ImGui.Button("Recentrer (V)"u8))
            {
                camera.Distance = Math.Max(camera.MinDistance, v.TotalHeight * 4.0);
                camera.Reset();
            }

            ImGui.Separator();
            if (ImGui.CollapsingHeader("Corps célestes"u8))
            {
                foreach (var b in game.System.Bodies.Values)
                {
                    var parent = b.Parent?.Name ?? "-";
                    ImGui.Text($"{b.Name,-10} R {b.Radius / 1000.0,7:0} km   SOI {b.Soi / 1e6,8:0.#} Mm   ({parent})");
                }
            }
        }
        ImGui.End();
    }

    /// <summary>Noms des corps et des vaisseaux sur la carte, avec un repère ; les plus proches d'abord.</summary>
    private static void DrawMapLabels(Apoapsis.Game.Game game)
    {
        var display = ImGui.GetIO().DisplaySize;
        var dl = ImGui.GetBackgroundDrawList();
        var font = ImGui.GetFont();
        var taken = new List<(float X, float Y)>();
        // Ordre de priorité : vaisseau actif, cible, autres vaisseaux, corps, débris.
        int Rank(Apoapsis.Game.MapLabelKind k) => k switch
        {
            Apoapsis.Game.MapLabelKind.Active => 0,
            Apoapsis.Game.MapLabelKind.Target => 1,
            Apoapsis.Game.MapLabelKind.Vessel => 2,
            Apoapsis.Game.MapLabelKind.Player => 1,
            Apoapsis.Game.MapLabelKind.Body => 3,
            Apoapsis.Game.MapLabelKind.Station => 4,
            _ => 4,
        };
        foreach (var label in game.MapLabels.OrderBy(l => Rank(l.Kind)).ThenBy(l => l.Distance))
        {
            var p = new float2((float)(label.X * display.X), (float)(label.Y * display.Y));
            // Étiquettes voisines empilées vers le bas (jusqu'à 4) plutôt que superposées.
            var shift = 0f;
            for (var k = 0; k < 4 && taken.Any(t => Math.Abs(t.X - p.X) < 90f && Math.Abs(t.Y - (p.Y + shift)) < 15f); k++)
                shift += 16f;
            if (taken.Any(t => Math.Abs(t.X - p.X) < 90f && Math.Abs(t.Y - (p.Y + shift)) < 15f))
                continue;
            taken.Add((p.X, p.Y + shift));

            var (color, size) = label.Kind switch
            {
                Apoapsis.Game.MapLabelKind.Active => (new ImColor8(90, 240, 120, 255), 16f),
                Apoapsis.Game.MapLabelKind.Target => (new ImColor8(255, 120, 220, 255), 15f),
                Apoapsis.Game.MapLabelKind.Vessel => (new ImColor8(240, 200, 90, 255), 14f),
                Apoapsis.Game.MapLabelKind.Debris => (new ImColor8(150, 150, 150, 200), 12f),
                Apoapsis.Game.MapLabelKind.Station => (new ImColor8(120, 200, 255, 220), 12f),
                Apoapsis.Game.MapLabelKind.Player => (new ImColor8(120, 220, 255, 255), 15f),
                _ => (new ImColor8(200, 215, 235, 230), 14f),
            };
            if (label.Kind != Apoapsis.Game.MapLabelKind.Body)
            {
                dl.AddCircle(p, 5f, color, 12, 1.5f);
                dl.AddLine(p + new float2(4f, -4f), p + new float2(12f, -12f), color, 1f);
            }
            var at = (label.Kind == Apoapsis.Game.MapLabelKind.Body ? p + new float2(8f, 6f) : p + new float2(14f, -22f)) + new float2(0f, shift);
            dl.AddText(font, size, at + new float2(1f, 1f), new ImColor8(0, 0, 0, 200), label.Name);
            dl.AddText(font, size, at, color, label.Name);
        }
    }

    /// <summary>Résumé d'une trajectoire prévue : impact, ou orbite après la traversée de l'atmosphère.</summary>
    private static void PredictionLines(Apoapsis.Game.Game game, Apoapsis.Game.Trajectory? path, string title)
    {
        if (path is null || (path.Impact is null && path.Exit is null))
            return;
        ImGui.Separator();
        var radius = path.Body.Radius;
        if (path.Impact is { } impact)
        {
            Safe.TextColored(new float4(1f, 0.4f, 0.3f, 1f), $"{title} : impact dans {Duration(impact.Ut - game.System.Ut)}");
            ImGui.Text($"  {impact.Speed:0} m/s, {Math.Abs(impact.Latitude):0.00}°{(impact.Latitude >= 0 ? "N" : "S")} {Math.Abs(impact.Longitude):0.00}°{(impact.Longitude >= 0 ? "E" : "O")}");
        }
        else if (path.Exit is { } exit)
        {
            Safe.TextColored(new float4(0.65f, 1f, 0.65f, 1f), $"{title} : aérofreinage");
            ImGui.Text(exit.E < 1.0
                ? $"  ensuite Apo {Dist(exit.Apoapsis() - radius)}, Péri {Dist(exit.Periapsis() - radius)}"
                : $"  ensuite trajectoire d'évasion, Péri {Dist(exit.Periapsis() - radius)}");
        }
    }

    private static string Dist(double meters) => Math.Abs(meters) switch
    {
        < 10_000.0 => $"{meters:0} m",
        < 10_000_000.0 => $"{meters / 1000.0:0.0} km",
        _ => $"{meters / 1e6:0.0} Mm",
    };

    private static string Duration(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(seconds, 0.0));
        return t.TotalDays >= 1.0 ? $"{(int)t.TotalDays} j {t:hh\\:mm}" : $"{t:hh\\:mm\\:ss}";
    }

    // ------------------------------------------------------------------ debug

    /// <summary>Compteur d'images dans le coin haut droit (réglage F1).</summary>
    private static void DrawFps()
    {
        var display = ImGui.GetIO().DisplaySize;
        var text = $"{_smoothedFps:0} FPS";
        var size = ImGui.CalcTextSize(text);
        var at = new float2(display.X - size.X - 12f, 8f);
        var dl = ImGui.GetForegroundDrawList();
        dl.AddText(at + new float2(1f, 1f), new ImColor8(0, 0, 0, 200), text);
        dl.AddText(at, new ImColor8(140, 255, 150, 255), text);
    }

    /// <summary>
    /// Fenêtre F1 : réglages rapides (ce que montre l'interface, mode photo, champs de vision, ombres),
    /// puis les infos techniques du moteur.
    /// </summary>
    private static void BuildDebugWindow(Renderer renderer, Apoapsis.Game.Game game, FlightCamera flightCamera)
    {
        ImGui.SetNextWindowPos(new float2(12f, ImGui.GetIO().DisplaySize.Y * 0.2f), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSize(new float2(440f, 0f), ImGuiCond.FirstUseEver);
        var open = true;
        if (ImGui.Begin("Réglages rapides (F1)"u8, ref open))
        {
            var changed = false;
            if (ImGui.CollapsingHeader("Interface"u8, ImGuiTreeNodeFlags.DefaultOpen))
            {
                changed |= ImGui.Checkbox("HUD de vol (orbite, systèmes, boule)"u8, ref HudSettings.Hud);
                changed |= ImGui.Checkbox("Barre du haut"u8, ref HudSettings.TopBar);
                Tip("Masquée en vol et sur la carte ; Échap ouvre toujours le menu."u8);
                changed |= ImGui.Checkbox("Notifications"u8, ref HudSettings.Toasts);
                changed |= ImGui.Checkbox("Repères (cible, gares, chaleur des pièces)"u8, ref HudSettings.Marks);
                changed |= ImGui.Checkbox("Compteur d'images"u8, ref HudSettings.Fps);
                var mfd = MfdUi.Open;
                if (ImGui.Checkbox("Écrans multifonctions (F2)"u8, ref mfd))
                    MfdUi.Open = mfd;
                ImGui.Checkbox("Infos de la planche (F10)"u8, ref FlightUi.ShowDeckInfo);
                ImGui.Checkbox("Réseau (N) : portées, orbite rouge sans liaison"u8, ref game.ShowCommNet);
                if (ImGui.Button("Mode photo"u8))
                {
                    HudSettings.Photo = true;
                    _showDebug = false;
                    game.Log("Mode photo : F1 pour rendre l'interface");
                }
                Tip("Masque toute l'interface en vol et sur la carte ; F1 la rend."u8);
                ImGui.SameLine();
                var free = PhotoCamera.Active;
                if (ImGui.Checkbox("Caméra libre"u8, ref free))
                    PhotoCamera.Set(free);
                Tip("Drone : touches de marche pour avancer et glisser, A / E pour descendre et monter, Maj plus vite, clic droit pour regarder, molette pour la vitesse. Le vaisseau ne reçoit plus de commandes."u8);
                ImGui.SameLine();
                if (ImGui.Button("Tout afficher"u8))
                {
                    HudSettings.Hud = HudSettings.TopBar = HudSettings.Toasts = HudSettings.Marks = true;
                    changed = true;
                }
                if (PhotoCamera.Active)
                    Safe.TextDisabled($"Caméra libre : {PhotoCamera.Speed:0} m/s (molette)");
            }

            if (ImGui.CollapsingHeader("Caméra et rendu"u8, ImGuiTreeNodeFlags.DefaultOpen))
            {
                var fov = (float)HudSettings.Fov;
                if (ImGui.SliderFloat("Champ extérieur"u8, ref fov, 30f, 100f, "%.0f°"u8))
                {
                    HudSettings.Fov = fov;
                    changed = true;
                }
                var cockpitFov = (float)flightCamera.CockpitFov;
                if (ImGui.SliderFloat("Champ en cabine"u8, ref cockpitFov, 20f, 90f, "%.0f°"u8))
                {
                    HudSettings.CockpitFov = flightCamera.CockpitFov = cockpitFov;
                    changed = true;
                }
                Tip("Aussi à la molette en cabine ; la valeur choisie ici revient à chaque vol."u8);
                var shadows = DisplaySettings.Shadows;
                if (ImGui.Checkbox("Ombres projetées"u8, ref shadows))
                {
                    DisplaySettings.Shadows = game.Shadows = shadows;
                    DisplaySettings.Save();
                }
                Safe.TextDisabled("Qualité, résolution et taille d'interface : Menu → Options."u8);
            }
            if (changed)
                HudSettings.Save();

            if (ImGui.CollapsingHeader("Infos techniques"u8))
            {
                var delta = ImGui.GetIO().DeltaTime;
                ImGui.Text($"GPU : {renderer.GpuName}");
                ImGui.Text($"Swapchain : {renderer.Width} x {renderer.Height}, {renderer.ImageCount} images");
                ImGui.Text($"Frame : {delta * 1000f:0.00} ms   ({_smoothedFps:0.0} FPS)");
                ImGui.Text($"Débris : {game.Debris.Count}");

                ImGui.Separator();
                ImGui.Text($"UT : {game.System.Ut:0} s depuis J2000");
                ImGui.Text($"SAS : {game.Vessel.SasMode}");

                if (game.Terrain is { } terrain)
                {
                    ImGui.Separator();
                    ImGui.Text($"Terrain voxel : {terrain.Body.Name} ({(game.TerrainVisible ? "affiché" : "masqué")})");
                    ImGui.Text($"Relief : {terrain.Field.Source}");
                    ImGui.Text($"Tronçons : {terrain.DrawnChunks} dessinés, {terrain.GpuChunks} sur le GPU, {terrain.PendingJobs} en attente");
                    ImGui.Text($"LOD : niveau {terrain.DeepestDrawnLevel} / {terrain.MaxLevel}");
                    ImGui.Text($"Sommets : {terrain.GpuVertices / 1000} k, indices {terrain.GpuIndices / 1000} k (arène {renderer.TerrainArenaUsage * 100f:0} %)");
                    ImGui.Text($"Maillage : {terrain.JobsDone} tâches, {terrain.MeshMilliseconds / Math.Max(terrain.JobsDone, 1):0.0} ms/tâche");
                }

                ImGui.Separator();
                if (ImGui.Button("Quitter le jeu"u8))
                    renderer.RequestClose();
            }
        }
        ImGui.End();
        if (!open)
            _showDebug = false;
    }
}
