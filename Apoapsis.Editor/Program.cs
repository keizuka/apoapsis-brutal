using System.Diagnostics;
using Apoapsis.Core;
using Apoapsis.Game;
using Apoapsis.Render;
using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace Apoapsis.Editor;

/// <summary>
/// Point d'entrée. Trois vues : vol (caméra poursuite/cockpit + HUD), carte
/// orbitale et atelier (VAB simplifié). Les commandes suivent KSP.
/// </summary>
public static partial class Program
{
    /// <summary>Champ de vision de la caméra extérieure (°) : réglage F1.</summary>
    private static float FovDeg => (float)HudSettings.Fov;
    private static int _cameraLogged;


    private static readonly HashSet<int> Down = [];

    public static void Main(string[] args)
    {
        // Journal dans un fichier : APOAPSIS_JOURNAL, et toujours sous Windows (pas de console).
        var journal = Environment.GetEnvironmentVariable("APOAPSIS_JOURNAL") is { Length: > 0 } path ? path
            : OperatingSystem.IsWindows() ? Path.Combine(Apoapsis.Core.DataPaths.UserData, "apoapsis-brutal", "journal.txt") : null;
        if (journal is not null)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(journal))!);
                var writer = new StreamWriter(journal, append: false) { AutoFlush = true };
                Console.SetOut(writer);
                Console.SetError(writer);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Pas de journal : le jeu tourne quand même.
            }
        }

        // --serveur [port] [--relais adresse] [--partie fichier] : serveur dédié sans fenêtre.
        if (args is ["--serveur", ..])
        {
            DedicatedServer.Run(args[1..]);
            return;
        }
        // --relais [port] : relais multijoueur sans fenêtre (sur une machine joignable).
        if (args is ["--relais", ..])
        {
            var port = args.Length > 1 && int.TryParse(args[1], out var p) ? p : Apoapsis.Game.Net.Relay.DefaultPort;
            using var relay = new Apoapsis.Game.Net.Relay(port);
            Console.WriteLine($"[relais] Apoapsis : relais à l'écoute sur le port {relay.Port} (Ctrl+C pour arrêter)");
            Thread.Sleep(Timeout.Infinite);
            return;
        }
        DisplaySettings.Load();
        HudSettings.Load();
        // APOAPSIS_CAMERA_LIBRE=1 : caméra libre dès le départ (captures).
        if (Environment.GetEnvironmentVariable("APOAPSIS_CAMERA_LIBRE") == "1")
            PhotoCamera.Set(true);
        DisplaySettings.BeforeRenderer();
        DisplaySettings.ApplyQuality();
        using var renderer = new Renderer("Apoapsis", DisplaySettings.Width, DisplaySettings.Height);
        DisplaySettings.Detect(renderer.IntegratedGpu, renderer.GpuName);
        Console.WriteLine($"[affichage] fenêtre {renderer.Width} × {renderer.Height} (demandé {DisplaySettings.Width} × {DisplaySettings.Height})");
        Controls.Load();
        var game = new Apoapsis.Game.Game { Shadows = DisplaySettings.Shadows };
        UiImages.Renderer = renderer;
        game.Saved += path => _thumbnailFor = path; // vignette à l'image suivante
        game.Recorder.AutoKeep = true;
        var mapCamera = new MapCamera();
        var flightCamera = new FlightCamera();
        // APOAPSIS_VUE=carte : démarre sur la carte (mise au point).
        if (Environment.GetEnvironmentVariable("APOAPSIS_VUE") == "carte")
        {
            game.View = ViewMode.Map;
            mapCamera.Distance = 2.5e7;
            // APOAPSIS_CARTE_DISTANCE=km : recul de la caméra (captures).
            if (double.TryParse(Environment.GetEnvironmentVariable("APOAPSIS_CARTE_DISTANCE"), System.Globalization.CultureInfo.InvariantCulture, out var mapKm))
                mapCamera.Distance = mapKm * 1000.0;
        }
        // APOAPSIS_VUE=atelier (VAB) ou hangar (le Faucon) : démarre dans l'éditeur.
        // Menu principal au lancement, sauf départ imposé pour la mise au point (APOAPSIS_VUE=menu le force).
        string[] debugStart = ["APOAPSIS_SITE", "APOAPSIS_VAISSEAU", "APOAPSIS_DEPART", "APOAPSIS_COCKPIT", "APOAPSIS_VUE",
            "APOAPSIS_STATION", "APOAPSIS_CAMERA", "APOAPSIS_MFD", "APOAPSIS_TETE", "APOAPSIS_HEBERGER", "APOAPSIS_REJOINDRE", "APOAPSIS_TUTORIEL", "APOAPSIS_VOL", "APOAPSIS_PARTIE"];
        if (Environment.GetEnvironmentVariable("APOAPSIS_VUE") is "menu" or "options" or "sauvegardes" or "journal" or "jouer" or "construire" or "editeur" or "editeur_moteurs"
            || debugStart.All(v => string.IsNullOrEmpty(Environment.GetEnvironmentVariable(v))))
            game.View = ViewMode.Menu;
        else
            MenuUi.FlightStarted = true;
        if (Environment.GetEnvironmentVariable("APOAPSIS_VUE") == "options")
            MenuUi.ShowOptions();
        if (Environment.GetEnvironmentVariable("APOAPSIS_VUE") == "journal")
            MenuUi.ShowJournal();
        if (Environment.GetEnvironmentVariable("APOAPSIS_VUE") == "sauvegardes")
            MenuUi.ShowSaves();
        if (Environment.GetEnvironmentVariable("APOAPSIS_VUE") is "jouer" or "construire" or "editeur")
            MenuUi.ShowSubmenu(Environment.GetEnvironmentVariable("APOAPSIS_VUE")!);
        // APOAPSIS_VUE=editeur_moteurs : éditeur de moteurs (APOAPSIS_MOTEUR=disposition,nombre,poussée kN,vide 0/1).
        if (Environment.GetEnvironmentVariable("APOAPSIS_VUE") == "editeur_moteurs")
        {
            PartEditor.Show(game, engines: true);
            if (Environment.GetEnvironmentVariable("APOAPSIS_MOTEUR")?.Split(',') is [var layout, var count, var thrust, var vac])
                PartEditor.Engines(game).SetEngineForCapture(layout, int.Parse(count),
                    double.Parse(thrust, System.Globalization.CultureInfo.InvariantCulture), vac == "1");
        }

        // APOAPSIS_VUE=editeur_pieces : éditeur de pièces ouvert (APOAPSIS_PIECE=perso_… : cette pièce ; APOAPSIS_PIECE_ROLE=cockpit… : une neuve de ce rôle).
        if (Environment.GetEnvironmentVariable("APOAPSIS_VUE") == "editeur_pieces")
        {
            var editor = PartEditor.Of(game);
            if (PartDesign.LoadAll().FirstOrDefault(d => d.Id == Environment.GetEnvironmentVariable("APOAPSIS_PIECE")) is { } design)
                editor.Open(design);
            else if (Environment.GetEnvironmentVariable("APOAPSIS_PIECE_ROLE") is { Length: > 0 } role)
                editor.NewOfRole(role);
            game.View = ViewMode.PartEditor;
            // APOAPSIS_POSTE_PERSO=1 : « Aménager le poste » aussitôt (APOAPSIS_POSTE_COPIE=id : copie de ce poste du jeu).
            if (Environment.GetEnvironmentVariable("APOAPSIS_POSTE_PERSO") == "1")
            {
                // APOAPSIS_PIECE_INTERIEUR=capsules/friendship7… : intérieur modélisé repris.
                editor.Design.Interior = Environment.GetEnvironmentVariable("APOAPSIS_PIECE_INTERIEUR") ?? "";
                editor.FitOut();
                if (PartEditor.DeckRequest is { } fitOut)
                {
                    PartEditor.DeckRequest = null;
                    OpenPlayerDeck(game, flightCamera, fitOut);
                    if (Environment.GetEnvironmentVariable("APOAPSIS_POSTE_COPIE") is { Length: > 0 } copy && CockpitEditorUi.CopyFromId(copy))
                        CockpitEditorUi.ApplyForCapture();
                }
            }
        }

        // APOAPSIS_VUE=centre : assis au poste FLIGHT (ou APOAPSIS_PUPITRE) de la salle du centre de mission.
        if (Environment.GetEnvironmentVariable("APOAPSIS_VUE") == "centre")
            game.EnterMissionControl(Environment.GetEnvironmentVariable("APOAPSIS_PUPITRE") ?? "FLIGHT");

        // APOAPSIS_VUE=centre_spatial : à pied au centre spatial (APOAPSIS_ANCRE : point d'arrivée).
        // APOAPSIS_ANCRE=x,y,z,cap : point du centre (m, X est, Y haut, Z sud) et cap (°, 0 = nord).
        if (Environment.GetEnvironmentVariable("APOAPSIS_VUE") == "centre_spatial")
        {
            var spawn = Environment.GetEnvironmentVariable("APOAPSIS_ANCRE") ?? "Spawn.Lobby";
            var at = spawn.Split(',').Select(t => double.TryParse(t, System.Globalization.CultureInfo.InvariantCulture, out var x) ? x : double.NaN).ToArray();
            if (at is [var px, var py, var pz, var heading] && !at.Any(double.IsNaN))
            {
                if (game.VisitCenter() && game.CenterOf() is { } center)
                {
                    var rad = heading * Math.PI / 180.0;
                    game.PlaceOnFoot(center, new DVec3(px, py, pz), new DVec3(Math.Sin(rad), 0.0, -Math.Cos(rad)));
                }
            }
            else
                game.VisitCenter(spawn);
            // APOAPSIS_PUPITRE=FIDO : assis à ce poste de la salle du centre de contrôle (captures).
            if (Environment.GetEnvironmentVariable("APOAPSIS_PUPITRE") is { Length: > 0 } role)
                game.CentreSeat = MissionControlScene.Desks.FirstOrDefault(d => d.Role == role);
        }

        var editorView = Environment.GetEnvironmentVariable("APOAPSIS_VUE");
        if (editorView is "atelier" or "hangar")
        {
            game.View = ViewMode.Vab;
            var editorCraft = Environment.GetEnvironmentVariable("APOAPSIS_VAISSEAU") ?? (editorView == "hangar" ? "faucon" : null);
            if (editorCraft is not null && Craft.Catalog().FirstOrDefault(c => c.Id == editorCraft).Craft is { } loaded)
            {
                EditorUi.Vab(game).Craft.Load(loaded);
                EditorUi.Vab(game).Frame();
            }
        }

        // APOAPSIS_VUE=poste : éditeur de planche de poste (lot 2), sans scène de jeu.
        if (Environment.GetEnvironmentVariable("APOAPSIS_VUE") == "poste")
        {
            CockpitEditorUi.Open = true;
            // Avec APOAPSIS_VAISSEAU (et APOAPSIS_COCKPIT=1, APOAPSIS_PLANCHE=1) : l'éditeur
            // s'ouvre par-dessus le poste 3D, pour voir ce qu'on déplace. Sans vaisseau :
            // plan 2D plein écran, sans scène.
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("APOAPSIS_VAISSEAU")))
            {
                game.View = ViewMode.Menu;
                MenuUi.FlightStarted = true;
            }
            else
            {
                game.View = ViewMode.Flight;
                MenuUi.FlightStarted = true;
                CockpitEditorUi.Preview3D = true;
                CockpitEditorUi.LargeView = Environment.GetEnvironmentVariable("APOAPSIS_POSTE_GRAND") == "1";
                FlightUi.ShowDeckInfo = Environment.GetEnvironmentVariable("APOAPSIS_DIAGNOSTIC") == "1";
                CockpitEditorUi.Reload3D = () => game.RebuildCockpit(CockpitEditorUi.CurrentDeckFile);
                // APOAPSIS_POSTE_PART=mercury… : ouvrir l'éditeur sur cette pièce (essais).
                if (Environment.GetEnvironmentVariable("APOAPSIS_POSTE_PART") is { Length: > 0 } partId)
                {
                    game.CockpitPartOverride = partId;
                    game.RebuildCockpit();
                }
                CockpitEditorUi.InitialPart = game.Cockpit?.Part.Id ?? "";
                // Changement de pièce à chaud : l'aperçu 3D reconstruit le poste de cette pièce.
                CockpitEditorUi.SelectPart = id =>
                {
                    game.CockpitPartOverride = id;
                    game.RebuildCockpit();
                };
            }
        }

        // APOAPSIS_PARTIE=fichier.json : reprend cette sauvegarde au démarrage (mise au point, captures).
        if (Environment.GetEnvironmentVariable("APOAPSIS_PARTIE") is { Length: > 0 } partie && game.Load(partie))
            MenuUi.FlightStarted = true;

        // APOAPSIS_VOL=fichier.json : rejoue ce vol enregistré (mise au point), à mi-parcours.
        if (Environment.GetEnvironmentVariable("APOAPSIS_VOL") is { Length: > 0 } volPath && FlightRecorder.Load(volPath) is { } vol && game.StartReplay(vol))
        {
            MenuUi.FlightStarted = true;
            game.Replay!.Time = (vol.Frames[0].Ut + vol.Frames[^1].Ut) / 2.0;
            game.Replay.Playing = false;
        }

        // APOAPSIS_TUTORIEL=orbite|amarrage|alunissage|colonie… : démarre ce tutoriel (mise au point).
        if (Tutorials.All.FirstOrDefault(t => t.Id == Environment.GetEnvironmentVariable("APOAPSIS_TUTORIEL")) is { } tutorial
            && game.Tutorial.Begin(game, tutorial))
            TutorialUi.Opened(tutorial);

        // APOAPSIS_COCKPIT=1 : démarre en vue intérieure (mise au point).
        flightCamera.Cockpit = Environment.GetEnvironmentVariable("APOAPSIS_COCKPIT") == "1";
        // APOAPSIS_TETE=lacet,tangage (degrés) : tête tournée au départ.
        if (Environment.GetEnvironmentVariable("APOAPSIS_TETE")?.Split(',') is [var yawText, var pitchText]
            && double.TryParse(yawText, System.Globalization.CultureInfo.InvariantCulture, out var yawDeg)
            && double.TryParse(pitchText, System.Globalization.CultureInfo.InvariantCulture, out var pitchDeg))
        {
            flightCamera.HeadYaw = yawDeg * Math.PI / 180.0;
            flightCamera.HeadPitch = pitchDeg * Math.PI / 180.0;
        }
        // APOAPSIS_FOV=degrés : champ de la vue intérieure (zoom de la molette).
        if (double.TryParse(Environment.GetEnvironmentVariable("APOAPSIS_FOV"),
                System.Globalization.CultureInfo.InvariantCulture, out var fovDeg))
            flightCamera.CockpitFov = Math.Clamp(fovDeg, 20.0, 90.0);

        // APOAPSIS_CAMERA=distance,lacet,tangage (m, degrés) : caméra poursuite au départ.
        if (Environment.GetEnvironmentVariable("APOAPSIS_CAMERA")?.Split(',') is [var distText, var camYaw, var camPitch]
            && double.TryParse(distText, System.Globalization.CultureInfo.InvariantCulture, out var camDist)
            && float.TryParse(camYaw, System.Globalization.CultureInfo.InvariantCulture, out var camYawDeg)
            && float.TryParse(camPitch, System.Globalization.CultureInfo.InvariantCulture, out var camPitchDeg))
        {
            flightCamera.Distance = camDist;
            flightCamera.Yaw = camYawDeg * MathF.PI / 180f;
            flightCamera.Pitch = camPitchDeg * MathF.PI / 180f;
        }

        var last = Stopwatch.GetTimestamp();

        // APOAPSIS_CAPTURE=chemin.png : capture après APOAPSIS_CAPTURE_DELAY s (15 par défaut), puis quitte.
        var capturePath = Environment.GetEnvironmentVariable("APOAPSIS_CAPTURE");
        var evaDebug = Environment.GetEnvironmentVariable("APOAPSIS_EVA") is "1" or "drapeau";
        // APOAPSIS_MENU_PIECE=id : ouvre le menu de réglages de cette pièce au départ (captures).
        if (Environment.GetEnvironmentVariable("APOAPSIS_MENU_PIECE") is { Length: > 0 } menuPart
            && game.Vessel.Parts.FirstOrDefault(p => p.Id == menuPart) is { } menuTarget)
            PartMenuUi.Open(menuTarget, [menuTarget], flight: true);
        // APOAPSIS_GAZ=1 : plein gaz au départ (captures d'un décollage d'avion).
        if (Environment.GetEnvironmentVariable("APOAPSIS_GAZ") == "1")
            game.Vessel.Throttle = 1.0;
        // APOAPSIS_ETAGES=n : n étages déclenchés au départ (captures d'une séparation).
        if (int.TryParse(Environment.GetEnvironmentVariable("APOAPSIS_ETAGES"), out var stagesAtStart))
            for (var i = 0; i < stagesAtStart; i++)
                game.Stage();
        // APOAPSIS_AUTO=orbite : pilote automatique engagé dès le départ (captures du décollage).
        if (Environment.GetEnvironmentVariable("APOAPSIS_AUTO") == "orbite")
            game.Autopilot.StartAscent(200e3);
        var flagDebug = Environment.GetEnvironmentVariable("APOAPSIS_EVA") == "drapeau";
        var roverDebug = Environment.GetEnvironmentVariable("APOAPSIS_EVA") == "lrv";
        var captureDelay = double.TryParse(Environment.GetEnvironmentVariable("APOAPSIS_CAPTURE_DELAY"),
            System.Globalization.CultureInfo.InvariantCulture, out var delay) ? delay : 15.0;
        var started = Stopwatch.GetTimestamp();

        // APOAPSIS_HEBERGER=1 ou APOAPSIS_REJOINDRE=adresse : session multijoueur dès le lancement.
        if (Environment.GetEnvironmentVariable("APOAPSIS_HEBERGER") == "1")
            game.Session = Apoapsis.Game.Net.Multiplayer.Host(Environment.GetEnvironmentVariable("APOAPSIS_JOUEUR") ?? "Hôte");
        else if (Environment.GetEnvironmentVariable("APOAPSIS_REJOINDRE") is { Length: > 0 } address)
            game.Session = Apoapsis.Game.Net.Multiplayer.Join(Environment.GetEnvironmentVariable("APOAPSIS_JOUEUR") ?? "Invité", address);

        // Son (OpenAL) ; APOAPSIS_SON=0 le coupe.
        using var audio = new FlightAudio();

        while (!renderer.WindowShouldClose)
        {
            renderer.PollEvents();

            var now = Stopwatch.GetTimestamp();
            var raw = Math.Clamp((now - last) / (double)Stopwatch.Frequency, 0.0, 0.25);
            last = now;
            var dt = SmoothDt(raw);
            // Réglage automatique : rendu baissé d'un cran si l'image reste lente en vol.
            if (game.View == ViewMode.Flight && !game.Paused && DisplaySettings.Tune(raw) is { } tuned)
                game.Log(tuned);

            // Backends ImGui d'abord : l'IO (clavier, souris, WantCapture*) est fraîche ensuite.
            renderer.BeginUiFrame();

            HandleInput(renderer.Window, game, mapCamera, flightCamera, dt);

            if (game.View == ViewMode.Map)
                mapCamera.Update(renderer.Window);
            else if (game.View == ViewMode.Flight)
            {
                // passage à pied (sortie, visite du centre spatial) : caméra derrière l'astronaute
                if (game.IsEva && !flightCamera.OnFoot)
                {
                    FrameOnFoot(flightCamera);
                    if (Environment.GetEnvironmentVariable("APOAPSIS_COCKPIT") == "1")
                        flightCamera.Cockpit = true;
                }
                flightCamera.OnFoot = game.IsEva;
                if (!PhotoCamera.Active)
                    flightCamera.Update(renderer.Window);
                else
                    flightCamera.Cockpit = false; // la caméra libre est dehors
            }

            // En multijoueur l'univers ne s'arrête pas quand un joueur est au menu ou au VAB.
            game.Paused = game.Session is null && game.View is ViewMode.Vab or ViewMode.Menu or ViewMode.PartEditor;
            game.Session?.Update(game, dt);
            // APOAPSIS_EVA=1 : sortie extravéhiculaire dès que le vaisseau est posé, ou par le sas de l'orbiteur soute
            // ouverte, sur le MMU (captures).
            if (evaDebug && (game.Vessel.Landed || game.Vessel.BayDoors > 0.9) && game.StartEva())
            {
                evaDebug = false;
                if (game.Vessel.Mmu)
                    flightCamera.Distance = 6.0;
                else
                    FrameOnFoot(flightCamera);
                if (Environment.GetEnvironmentVariable("APOAPSIS_COCKPIT") == "1")
                    flightCamera.Cockpit = true;
            }
            if (flagDebug && game.IsEva && game.PlantFlag())
                flagDebug = false;
            if (roverDebug && game.CanDeployRover && game.DeployRover() is { } deployed)
            {
                roverDebug = false;
                while (game.Vessel != deployed)
                    game.SwitchVessel(1);
            }
            var tUpdate = Stopwatch.GetTimestamp();
            game.Update(dt);
            _updateMs = (Stopwatch.GetTimestamp() - tUpdate) * 1000.0 / Stopwatch.Frequency;

            var ut = game.System.Ut;
            var refAbs = game.System.AbsolutePosition(game.Vessel.RefBody, ut);

            DVec3 camPos, forward, up;
            if (game.View == ViewMode.Menu)
            {
                MenuUi.Camera(game, Stopwatch.GetElapsedTime(started).TotalSeconds, out camPos, out forward, out up);
            }
            else if (game.View == ViewMode.Map)
            {
                mapCamera.GetBasis(game.Vessel.RelativePosition(ut), out var camRel, out forward, out up);
                camPos = refAbs + camRel;

                // Clic gauche près de l'orbite : nœud de manœuvre à ce point.
                var leftDown = Glfw.PInvoke.GetMouseButton(renderer.Window, Glfw.Constants.GLFW_MOUSE_BUTTON_LEFT) == Glfw.Constants.GLFW_PRESS;
                if (leftDown && !_leftWasDown && !ImGui.GetIO().WantCaptureMouse
                    && PickOrbit(renderer, game, camPos, forward, up, Math.Tan(FovDeg * Math.PI / 360.0), (double)renderer.Width / renderer.Height) is { } pickUt)
                    game.Maneuvers.AddAt(pickUt);
                _leftWasDown = leftDown;
            }
            else if (flightCamera.Cockpit && game.View == ViewMode.Flight && game.Cockpit is { } cockpit)
            {
                // Vue intérieure : œil du pilote, tête tournée au clic droit.
                cockpit.CameraBasis(game.Vessel, game.VesselPosition(), flightCamera.HeadYaw, flightCamera.HeadPitch,
                    out camPos, out forward, out up);
            }
            else
            {
                // Près du sol (altitude radar < 20 km), caméra calée sur l'horizon.
                DVec3? localUp = game.RadarAltitude < 20_000.0 ? game.Vessel.Position.Normalized() : null;
                // APOAPSIS_CAMERA_PIECE=id : caméra centrée sur cette pièce, du vaisseau ou d'un débris (captures).
                var focus = game.VesselPosition();
                if (FocusPart is { Length: > 0 } fp && game.Vessel.Parts.FirstOrDefault(p => p.Id == fp) is { } fpart)
                    focus += game.Vessel.Attitude.Rotate(fpart.Position - game.Vessel.CenterOfMassLocal);
                // … ou d'un débris (le SLA resté sur le S-IVB après la séparation du CSM).
                else if (FocusPart is { Length: > 0 } fd && game.Debris.FirstOrDefault(d => d.Parts.Any(p => p.Id == fd)) is { } debris)
                    focus = game.System.AbsolutePosition(debris.RefBody, game.System.Ut) + debris.Position
                            + debris.Attitude.Rotate(debris.Parts.First(p => p.Id == fd).Position - debris.CenterOfMassLocal);
                flightCamera.GetBasis(game.Vessel, focus, out camPos, out forward, out up, localUp);
                // APOAPSIS_CAMERA_LOCAL=x,y,z (m, repère du vaisseau) : caméra posée à ce décalage de
                // la pièce visée, tournée vers elle, haut = +Y du vaisseau (captures d'une face précise).
                if (CameraLocal is { } offset)
                {
                    camPos = focus + game.Vessel.Attitude.Rotate(offset);
                    forward = (focus - camPos).Normalized();
                    up = game.Vessel.Attitude.Rotate(DVec3.UnitY);
                    up -= forward * up.Dot(forward);
                    up = up.LengthSquared() > 1e-12 ? up.Normalized() : game.Vessel.Attitude.Rotate(DVec3.UnitZ);
                }

                // Caméra poursuite sous le relief : on la remonte et on revise le vaisseau.
                var lifted = game.KeepAboveGround(camPos);
                if (lifted != camPos && !flightCamera.Cockpit)
                {
                    camPos = lifted;
                    forward = (game.VesselPosition() - camPos).Normalized();
                    up -= forward * up.Dot(forward);
                    up = up.LengthSquared() > 1e-12 ? up.Normalized() : DVec3.UnitY;
                }
            }

            if (Environment.GetEnvironmentVariable("APOAPSIS_CAMERA_DEBUG") == "1" && game.IsEva && _cameraLogged < 3)
            {
                _cameraLogged++;
                var rel = camPos - game.VesselPosition();
                var vv = game.Vessel;
                var bodyUp = vv.Position.Normalized();
                var suitUp = vv.Attitude.Rotate(DVec3.UnitY);
                Console.WriteLine($"[caméra] écart ({rel.X:0.00},{rel.Y:0.00},{rel.Z:0.00}) " +
                                  $"visée ({forward.X:0.00},{forward.Y:0.00},{forward.Z:0.00}) " +
                                  $"haut ({up.X:0.00},{up.Y:0.00},{up.Z:0.00}) cockpit={flightCamera.Cockpit} " +
                                  $"posÉ {vv.Position.Length()/1e3:0} km, upCorps ({bodyUp.X:0.00},{bodyUp.Y:0.00},{bodyUp.Z:0.00}) " +
                                  $"upSuit ({suitUp.X:0.00},{suitUp.Y:0.00},{suitUp.Z:0.00}) posé={vv.Landed}");
            }
            // Assis à un pupitre de la salle du centre de contrôle : œil fixe face à ses écrans.
            var seated = game.View == ViewMode.Flight ? game.CentreSeatView() ?? game.TripView() : null;
            if (seated is { } seat)
                (camPos, forward, up) = (seat.Eye, seat.Forward, (seat.Up - seat.Forward * seat.Up.Dot(seat.Forward)).Normalized());
            // Caméra libre (mode photo, réglages F1).
            else if (PhotoCamera.Active && game.View == ViewMode.Flight)
                PhotoCamera.Apply(renderer.Window, game, dt, ref camPos, ref forward, ref up);
            // Rejeu en mode film : plans automatiques.
            else if (CinemaCamera.Active && game.Replay is not null && game.View == ViewMode.Flight)
                CinemaCamera.Apply(game, dt, ref camPos, ref forward, ref up);
            var inCockpit = flightCamera.Cockpit && game.View == ViewMode.Flight && game.Cockpit is not null;
            // À pied à la première personne : même champ de vision et même son que le poste.
            var firstPerson = inCockpit || (flightCamera.Cockpit && game.View == ViewMode.Flight && game.IsEva) || seated is not null;
            VesselMesh.HideSuitOf = firstPerson ? game.Vessel : null;
            var tanFov = (float)Math.Tan((firstPerson ? flightCamera.CockpitFov : FovDeg) * Math.PI / 360.0);
            var aspect = (float)renderer.Width / renderer.Height;
            var pixelAngle = 2f * tanFov / renderer.Height;
            audio.Update(game, firstPerson, dt);

            // Clic droit bref (sans glisser) sur une pièce du vaisseau : son menu de réglages.
            if (game.View == ViewMode.Flight && !inCockpit)
            {
                var rightDown = Glfw.PInvoke.GetMouseButton(renderer.Window, Glfw.Constants.GLFW_MOUSE_BUTTON_RIGHT) == Glfw.Constants.GLFW_PRESS;
                Glfw.PInvoke.GetCursorPos(renderer.Window, out var cx, out var cy);
                if (rightDown && !_rightWasDown)
                    (_rightPressX, _rightPressY, _rightPressTime) = (cx, cy, Environment.TickCount64);
                if (!rightDown && _rightWasDown && !ImGui.GetIO().WantCaptureMouse
                    && Math.Abs(cx - _rightPressX) + Math.Abs(cy - _rightPressY) < 6.0 && Environment.TickCount64 - _rightPressTime < 400
                    && CursorRay(renderer, forward, up, tanFov, aspect) is { } pickRay
                    && PartMenuUi.Pick(game.Vessel, game.VesselPosition(), camPos, pickRay) is { } picked)
                {
                    // Symétriques : même pièce à la même distance de l'axe et à la même hauteur.
                    var group = game.Vessel.Parts.Where(q => q.Id == picked.Id
                        && Math.Abs(q.Position.Y - picked.Position.Y) < 0.05
                        && Math.Abs(new DVec3(q.Position.X, 0, q.Position.Z).Length() - new DVec3(picked.Position.X, 0, picked.Position.Z).Length()) < 0.05);
                    PartMenuUi.Open(picked, group, flight: true);
                }
                _rightWasDown = rightDown;
            }

            // Poses à la souris (gares, tuyaux, lignes, voies, évitements) : voir Program.Colonies.cs.
            if (game.View == ViewMode.Flight && !inCockpit)
                ColonyMouse(renderer, game, camPos, forward, up, tanFov, aspect, ut);

            // Jauges d'échauffement sur les pièces chaudes (vue extérieure).
            FlightUi.HeatGauges.Clear();
            if (game.View == ViewMode.Flight && !inCockpit)
            {
                var vesselRel = game.VesselPosition() - camPos;
                foreach (var part in game.Vessel.Parts)
                {
                    var ratio = part.Temperature / part.MaxTemp;
                    var shield = part.Module<HeatshieldModule>();
                    if (ratio < 0.4 && shield is not { Ablating: > 0.0 })
                        continue;
                    var at = vesselRel + game.Vessel.Attitude.Rotate(part.Position - game.Vessel.CenterOfMassLocal);
                    if (ScreenPoint(at, forward, up, tanFov, aspect) is { } screen)
                        FlightUi.HeatGauges.Add((screen, ratio, shield is null ? -1.0 : shield.Ablator / Math.Max(shield.Capacity, 1e-9)));
                }
            }

            // Repères des colonies : cible de surface, noms des gares (Program.Colonies.cs).
            FlightUi.CenterMarks.Clear();
            ColonyMarks(game, camPos, forward, up, tanFov, aspect, ut, game.View == ViewMode.Flight && !inCockpit);
            if (game.View == ViewMode.Flight && !inCockpit && game.CenterOnFoot() is { } onFoot)
            {
                var center = onFoot.Center;
                foreach (var (anchor, name, _, far) in Apoapsis.Game.Game.Landmarks)
                {
                    if (!center.Anchors.TryGetValue(anchor, out var a))
                        continue;
                    var flat = new DVec3(a.Position.X - onFoot.Local.X, 0.0, a.Position.Z - onFoot.Local.Z).Length();
                    if (flat > (far ? 3000.0 : 60.0) || flat < 2.0)
                        continue;
                    var label = a.Position + new DVec3(0.0, far ? 6.0 : 2.5, 0.0);
                    if (ScreenPoint(game.CenterPoint(center, label) - camPos, forward, up, tanFov, aspect) is { } screen)
                        FlightUi.CenterMarks.Add((screen, name, flat));
                }
                var look = center.ToLocal(center.ToBody(onFoot.Local)
                    + Apoapsis.Game.BodyFrame.At(game.Vessel.RefBody, game.System.Ut).ToBody(forward)) - onFoot.Local;
                FlightUi.CenterHeading = (Math.Atan2(look.X, -look.Z) * 180.0 / Math.PI + 360.0) % 360.0;
            }

            // Cockpit : manette des gaz saisie à la souris, réticule de visée du nez.
            FlightUi.Boresight = null;
            if (inCockpit && game.Cockpit is { } grip)
            {
                GrabThrottle(renderer, game, grip, camPos, forward, up, tanFov, aspect);
                ClickSwitches(renderer, game, grip, camPos, forward, up, tanFov, aspect);
                ClickModelSwitches(renderer, game, grip, camPos, forward, up, tanFov, aspect);
                ClickDsky(renderer, game, grip, camPos, forward, up, tanFov, aspect);
                FlightUi.Boresight = ScreenPoint(game.Vessel.Attitude.Rotate(DVec3.UnitY), forward, up, tanFov, aspect);
            }

            var t0 = Stopwatch.GetTimestamp();
            if (game.View == ViewMode.PartEditor)
            {
                // Éditeur de pièces : la pièce seule dans le VAB ou le hangar.
                var parts = PartEditor.Active(game);
                parts.Update(renderer);
                renderer.SetScene(parts.BuildScene(renderer, Stopwatch.GetElapsedTime(started).TotalSeconds));
            }
            else if (game.View == ViewMode.Vab)
            {
                // VAB / hangar : bâtiment et vaisseau en cours d'assemblage, sa propre caméra.
                var vab = EditorUi.Vab(game);
                vab.Update(renderer, dt);
                renderer.SetScene(vab.BuildScene(renderer, Stopwatch.GetElapsedTime(started).TotalSeconds));
            }
            else
                renderer.SetScene(game.BuildScene(camPos, forward, up, tanFov, aspect, pixelAngle, inCockpit));
                if (Profile)
                    _cameraJolts.Add(game.CameraInBody(camPos), dt);
            var t1 = Stopwatch.GetTimestamp();
            // Taille de l'interface (Options → Affichage), pour toutes les vues.
            ImGui.GetStyle().FontScaleMain = DisplaySettings.UiFactor(renderer.Height);
            // Vignette d'une sauvegarde : l'image qui suit, sans l'interface pour une sauvegarde à la main
            // (l'automatique la garde : pas de clignotement toutes les quelques minutes).
            var thumbnail = _thumbnailFor;
            _thumbnailFor = null;
            if (thumbnail is not null && !Path.GetFileName(thumbnail).StartsWith("auto", StringComparison.Ordinal)
                || HudSettings.Photo && game.View is ViewMode.Flight or ViewMode.Map)
            {
            }
            else if (CockpitEditorUi.Open)
                CockpitEditorUi.Build();
            else if (game.View == ViewMode.Menu)
                MenuUi.Build(game, renderer, audio);
            else if (game.View == ViewMode.PartEditor)
            {
                if (PartEditor.Active(game).BuildUi())
                    MenuUi.ShowEditor(game);
                TutorialUi.Build(game);
                if (PartEditor.DeckRequest is { } fitOut)
                {
                    PartEditor.DeckRequest = null;
                    OpenPlayerDeck(game, flightCamera, fitOut);
                }
            }
            else
                EditorUi.Build(renderer, game, mapCamera, flightCamera);
            if (thumbnail is not null)
                renderer.RequestCapture(Apoapsis.Game.Game.ThumbnailPath(thumbnail), 320);

            // Cockpit : la planche se dessine dans le contexte ImGui de la toile, avec
            // pour souris le curseur projeté sur la planche 3D. Le poste Apollo a une
            // planche en vraie 3D : pas de toile.
            if (inCockpit && game.Cockpit is { HasMdus: true } meds)
            {
                // Navette : les 11 écrans MEDS, chacun dans sa tuile de la toile.
                renderer.BeginCanvasFrame(null, false, (float)dt);
                ShuttleMedsUi.Build(game, meds, (float)dt);
                renderer.EndCanvasFrame();
            }
            else if (inCockpit && game.Cockpit is { HasScreens: true } screens)
            {
                renderer.BeginCanvasFrame(null, false, (float)dt);
                CockpitScreenUi.Build(game);
                renderer.EndCanvasFrame();
            }
            else if (inCockpit && game.Cockpit is { HasCanvas: true } panel)
            {
                renderer.BeginCanvasFrame(PanelCursor(renderer, game, panel, camPos, forward, up, tanFov, aspect),
                    Glfw.PInvoke.GetMouseButton(renderer.Window, Glfw.Constants.GLFW_MOUSE_BUTTON_LEFT) == Glfw.Constants.GLFW_PRESS,
                    (float)dt);
                CockpitPanelUi.Build(game);
                renderer.EndCanvasFrame();
            }
            var t2 = Stopwatch.GetTimestamp();
            renderer.RenderFrame();
            var t3 = Stopwatch.GetTimestamp();

            // APOAPSIS_PROFIL=1 : temps moyens (ms) de la scène, de l'interface et du rendu, toutes les 2 s.
            if (Profile)
            {
                _profile.Scene += (t1 - t0) * 1000.0 / Stopwatch.Frequency;
                _profile.Ui += (t2 - t1) * 1000.0 / Stopwatch.Frequency;
                _profile.Render += (t3 - t2) * 1000.0 / Stopwatch.Frequency;
                _profile.Update += raw * 1000.0;
                _profile.Vessel += game.SceneTimings.Vessel;
                _profile.Physics += _updateMs;
                _profile.Complexes += game.SceneTimings.Complexes;
                _profile.Terrain += game.SceneTimings.Terrain;
                if (double.IsFinite(renderer.GpuMilliseconds))
                {
                    _profile.Gpu += renderer.GpuMilliseconds;
                    _profile.GpuWorst = Math.Max(_profile.GpuWorst, renderer.GpuMilliseconds);
                }
                // Pire image (à-coups) et ce qui l'a coûtée.
                if (raw * 1000.0 > _profile.Worst)
                    (_profile.Worst, _profile.WorstWhat) = (raw * 1000.0,
                        $"scène {(t1 - t0) * 1000.0 / Stopwatch.Frequency:0.0}, interface {(t2 - t1) * 1000.0 / Stopwatch.Frequency:0.0}, rendu {(t3 - t2) * 1000.0 / Stopwatch.Frequency:0.0}, physique {_updateMs:0.0}");
                if (++_profile.Frames >= 120)
                {
                    var n = _profile.Frames;
                    if (game.Terrain is { } t)
                        Console.WriteLine($"[profil] terrain : {t.DrawnChunks} tronçons, attente {t.PendingJobs}, {t.JobsDone} tâches ({t.EmptyJobs} vides, {t.DiscardedJobs} jetées, {t.RepeatJobs} refaites, {t.EvictedChunks} évincés), "
                                          + $"{t.MeshMilliseconds / Math.Max(t.JobsDone, 1):0.0} ms/tâche, niveau {t.DeepestDrawnLevel}/{t.MaxLevel}");
                    Console.WriteLine($"[profil] image {_profile.Update / n:0.0} ms : scène {_profile.Scene / n:0.00}, interface {_profile.Ui / n:0.00}, rendu {_profile.Render / n:0.00}, physique {_profile.Physics / n:0.00} (vaisseau {_profile.Vessel / n:0.00}, complexes {_profile.Complexes / n:0.00}, terrain {_profile.Terrain / n:0.00}) ; pire image {_profile.Worst:0.0} ms ({_profile.WorstWhat})");
                    // Fluidité réelle : temps GPU mesuré par horodatages, et à-coups de la caméra (accélération
                    // anormale d'une image à l'autre dans le repère du corps : plus de 5 mm de saut).
                    var (jolts, jolt) = _cameraJolts.Jolts(0.005);
                    Console.WriteLine($"[fluidite] gpu {_profile.Gpu / n:0.0} ms (pire {_profile.GpuWorst:0.0}) ; caméra : {jolts} à-coup(s), plus grand {jolt * 1000.0:0.0} mm");
                    _cameraJolts.Clear();
                    _profile = default;
                }
            }

            // APOAPSIS_SAUVER=nom : sauvegarde nommée au bout de 5 s (vignette, mise au point).
            if (_saveAt is { } saveName && Stopwatch.GetElapsedTime(started).TotalSeconds > 5.0)
            {
                _saveAt = null;
                game.Save(Apoapsis.Game.Game.SlotPath(saveName));
            }

            if (capturePath is not null)
            {
                // APOAPSIS_CAPTURE_SERIE=n : n images consécutives (chemin_000.png…), pour voir ce qui
                // change d'une image à l'autre (scintillement, objets qui sautent).
                if (renderer.LastCapture == SeriesPath(capturePath, _seriesDone))
                    _seriesDone++;
                if (_seriesDone >= SeriesCount)
                    renderer.RequestClose();
                else if (Stopwatch.GetElapsedTime(started).TotalSeconds > captureDelay && _seriesRequested != _seriesDone)
                {
                    renderer.RequestCapture(SeriesPath(capturePath, _seriesDone));
                    _seriesRequested = _seriesDone;
                }
            }

            // Contrat « life-span of one frame » des ImString interpolés.
            ImString.SharedStorage.Reset();
        }
    }

    private static bool _leftWasDown;

    /// <summary>Instant de l'orbite du vaisseau le plus proche du curseur à l'écran (moins de 14 px), ou null.</summary>
    private static double? PickOrbit(Renderer renderer, Apoapsis.Game.Game game, DVec3 camPos, DVec3 forward, DVec3 up,
        double tanFov, double aspect)
    {
        Glfw.PInvoke.GetCursorPos(renderer.Window, out var mx, out var my);
        var display = ImGui.GetIO().DisplaySize;
        if (display.X <= 0f || display.Y <= 0f)
            return null;

        var v = game.Vessel;
        var ut = game.System.Ut;
        var orbit = v.OsculatingOrbit;
        var refAbs = game.System.AbsolutePosition(v.RefBody, ut);
        var right = forward.Cross(up).Normalized();
        var camUp = right.Cross(forward);
        var span = orbit.E < 1.0 ? Math.PI : orbit.MaxTrueAnomaly() - 0.05;

        var best = double.PositiveInfinity;
        double? bestNu = null;
        for (var i = 0; i <= 720; i++)
        {
            var nu = -span + 2.0 * span * i / 720.0;
            var p = refAbs + orbit.PositionAtTrue(nu) - camPos;
            var z = p.Dot(forward);
            if (z <= 0.0)
                continue;
            var sx = (p.Dot(right) / (z * tanFov * aspect) * 0.5 + 0.5) * display.X;
            var sy = (-p.Dot(camUp) / (z * tanFov) * 0.5 + 0.5) * display.Y;
            var d = Math.Sqrt((sx - mx) * (sx - mx) + (sy - my) * (sy - my));
            if (d < best)
                (best, bestNu) = (d, nu);
        }

        return best < 14.0 && bestNu is { } found ? orbit.NextTimeAtTrue(found, ut) : null;
    }

    private static readonly bool Profile = Environment.GetEnvironmentVariable("APOAPSIS_PROFIL") == "1";
    private static (int Frames, double Scene, double Ui, double Render, double Update, double Vessel, double Complexes, double Terrain, double Physics, double Worst, string WorstWhat, double Gpu, double GpuWorst) _profile;

    /// <summary>Positions de la caméra dans le repère du corps, image par image (APOAPSIS_PROFIL).</summary>
    private static readonly Apoapsis.Game.CameraTrack _cameraJolts = new();
    private static double _updateMs;

    private static readonly int SeriesCount = int.TryParse(Environment.GetEnvironmentVariable("APOAPSIS_CAPTURE_SERIE"), out var n) ? Math.Max(n, 1) : 1;
    private static int _seriesDone, _seriesRequested = -1;

    /// <summary>Sauvegarde dont il faut prendre la vignette à la prochaine image (voir Game.Saved).</summary>
    private static string? _thumbnailFor;

    private static string? _saveAt = Environment.GetEnvironmentVariable("APOAPSIS_SAUVER") is { Length: > 0 } name ? name : null;

    private static string SeriesPath(string path, int index) =>
        SeriesCount <= 1 ? path : Path.ChangeExtension(path, null) + $"_{index:000}.png";

    private static readonly double[] _dtHistory = new double[8];
    private static int _dtIndex, _dtFilled;
    private static double _dtDebt;

    /// <summary>
    /// Pas de temps lissé : moyenne des 8 dernières images. Quand le rendu oscille autour de la
    /// synchro verticale (16,7 / 33 ms à 60 Hz), le pas brut fait avancer le monde par à-coups
    /// sous la caméra ; la moyenne garde un mouvement régulier. L'écart avec le temps réel est
    /// rendu peu à peu (pas de dérive) ; un vrai blocage (> 100 ms) passe tel quel.
    /// </summary>
    private static double SmoothDt(double raw)
    {
        if (raw > 0.1)
        {
            (_dtFilled, _dtDebt) = (0, 0.0);
            return raw;
        }
        _dtHistory[_dtIndex] = raw;
        _dtIndex = (_dtIndex + 1) % _dtHistory.Length;
        _dtFilled = Math.Min(_dtFilled + 1, _dtHistory.Length);
        var mean = 0.0;
        for (var i = 0; i < _dtFilled; i++)
            mean += _dtHistory[i];
        mean /= _dtFilled;
        _dtDebt += raw - mean;
        var dt = Math.Max(mean + _dtDebt * 0.1, 0.0);
        _dtDebt -= dt - mean;
        return dt;
    }

    private static bool _throttleWasDown;
    private static bool _throttleDrag;
    private static bool _dskyWasDown;
    private static bool _dskyScripted;
    private static readonly long _dskyScriptStart = Environment.TickCount64;

    private static bool _switchWasDown;

    /// <summary>Interrupteurs 3D de la planche Apollo : survol et clic.</summary>
    private static void ClickSwitches(Renderer renderer, Apoapsis.Game.Game game, CockpitInterior cockpit,
        DVec3 camPos, DVec3 forward, DVec3 up, double tanFov, double aspect)
    {
        if (cockpit.HasCanvas)
            return;
        var ray = CursorRay(renderer, forward, up, tanFov, aspect);
        cockpit.SwitchHot = ray is { } r ? cockpit.SwitchAt(game.Vessel, game.VesselPosition(), camPos, r) : -1;

        var leftDown = Glfw.PInvoke.GetMouseButton(renderer.Window, Glfw.Constants.GLFW_MOUSE_BUTTON_LEFT) == Glfw.Constants.GLFW_PRESS;
        var pressed = leftDown && !_switchWasDown;
        _switchWasDown = leftDown;
        var index = cockpit.SwitchHot;
        if (!pressed || index < 0)
            return;

        // Éditeur ouvert : le clic sélectionne le contrôle (sans l'actionner, pour ne
        // pas déclencher un abandon ou une séparation en pleine mise au point).
        if (CockpitEditorUi.Preview3D)
        {
            CockpitEditorUi.SelectFrom3D(index);
            return;
        }

        cockpit.PressSwitch(index);
        CockpitActions.Apply(game, cockpit.ActionAt(index), cockpit.ParamAt(index), cockpit.ArgAt(index));
    }

    private static bool _modelSwitchWasDown;

    /// <summary>Nom affiché d'une scène ouverte depuis un hall du centre spatial.</summary>
    public static string SceneLabel(string scene) => scene switch
    {
        "atelier" => "atelier d'assemblage (VAB)",
        "hangar" => "hangar des avions",
        "centre" => "centre de mission",
        "reseau" => "réseau de communications",
        _ => scene,
    };

    /// <summary>Ouvre la scène d'un hall du centre spatial : atelier, hangar, centre de mission
    /// ou carte du réseau.</summary>
    public static void EnterScene(Apoapsis.Game.Game game, string scene)
    {
        switch (scene)
        {
            case "atelier" or "hangar":
            {
                var vab = EditorUi.Vab(game);
                if (scene == "hangar" && !vab.Hangar)
                {
                    if (Craft.Catalog().FirstOrDefault(c => c.Id == "faucon").Craft is { } faucon)
                        vab.Craft.Load(faucon);
                    vab.Craft.Mode = "hangar";
                }
                else if (scene == "atelier" && vab.Hangar)
                    vab.Craft.Mode = "";
                vab.Frame();
                game.View = ViewMode.Vab;
                break;
            }
            case "centre":
                EditorUi.OpenMissionControl(game);
                break;
            case "reseau":
                game.View = ViewMode.Map;
                game.ShowCommNet = true;
                break;
        }
        game.Log($"Centre spatial : {SceneLabel(scene)}");
    }
    private static bool _geminiScripted;

    /// <summary>
    /// Commandes des postes modélisés (Apollo CM et LM, Friendship 7, navette) : survol (surbrillance), clic (un levier à trois
    /// positions monte ou descend selon la moitié visée), effets en vol, et leviers alignés
    /// sur l'état du vaisseau.
    /// </summary>
    private static void ClickModelSwitches(Renderer renderer, Apoapsis.Game.Game game, CockpitInterior cockpit,
        DVec3 camPos, DVec3 forward, DVec3 up, double tanFov, double aspect)
    {
        if (cockpit.ModelSwitches.Count == 0)
            return;
        var mercury = cockpit.SwitchTableId == "mercury_ma6";
        var shuttle = cockpit.SwitchTableId == "navette_ov104";
        var lm = cockpit.SwitchTableId == "apollo_lm";
        var gemini = cockpit.SwitchTableId == GeminiSwitchActions.Table;
        if (mercury)
            MercurySwitchActions.Sync(game, cockpit);
        else if (gemini)
        {
            GeminiSwitchActions.Sync(game, cockpit);
            // Essai automatisé : APOAPSIS_GEMINI_KEYS=sep,mode:3,start,clear,2,0,readout : commandes
            // du poste de Gemini quelques secondes après le départ (sep = SEP SPCFT, mode:n =
            // sélecteur COMPUTER, set:CDR.FDI_SOURCE=2 = commande mise à un état, chiffres =
            // clavier de l'MDIU, place = siège de droite).
            if (!_geminiScripted && Environment.GetEnvironmentVariable("APOAPSIS_GEMINI_KEYS") is { Length: > 0 } script
                && Environment.TickCount64 - _dskyScriptStart > 4000)
            {
                _geminiScripted = true;
                foreach (var step in script.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (step == "place")
                    {
                        game.SwapSeat();
                        continue;
                    }
                    if (step.StartsWith("mode:", StringComparison.Ordinal) && int.TryParse(step[5..], out var mode))
                    {
                        cockpit.SetSwitchState("PEDESTAL.COMPUTER_MODE", mode);
                        game.Obc.Update(game, 0.0);
                        continue;
                    }
                    if (step.StartsWith("set:", StringComparison.Ordinal) && step[4..].Split('=') is [var switchName, var stateText]
                        && int.TryParse(stateText, out var switchState))
                    {
                        cockpit.SetSwitchState(switchName, switchState);
                        continue;
                    }
                    var name = step switch
                    {
                        "sep" => "CENTER.SEP_SPCFT", "start" => "PEDESTAL.COMP_START", "reset" => "PEDESTAL.COMP_RESET",
                        "clear" => "PLT.MDIU_CLEAR", "readout" => "PLT.MDIU_READ_OUT", "enter" => "PLT.MDIU_ENTER",
                        "0" => "PLT.MDIU_ZERO", [>= '1' and <= '9'] => "PLT.MDIU_KEYS.Key_" + step,
                        _ => step,
                    };
                    GeminiSwitchActions.Apply(game, cockpit, name, 1);
                }
            }
        }
        else if (shuttle)
            ShuttleSwitchActions.Sync(game, cockpit);
        else if (lm)
            LmSwitchActions.Sync(game, cockpit);
        else
            ApolloSwitchActions.Sync(game, cockpit);
        var hit = CursorRay(renderer, forward, up, tanFov, aspect) is { } ray
            ? cockpit.ModelSwitchAt(game.Vessel, game.VesselPosition(), camPos, ray)
            : null;
        cockpit.ModelSwitchHot = hit?.Index ?? -1;
        var leftDown = Glfw.PInvoke.GetMouseButton(renderer.Window, Glfw.Constants.GLFW_MOUSE_BUTTON_LEFT) == Glfw.Constants.GLFW_PRESS;
        var pressed = leftDown && !_modelSwitchWasDown;
        _modelSwitchWasDown = leftDown;
        if (!pressed || _throttleDrag || hit is not { } target)
            return;
        foreach (var (name, state) in cockpit.PressModelSwitch(target.Index, target.Upper))
        {
            game.Checklist.OnSwitch(name);
            if (mercury)
                MercurySwitchActions.Apply(game, cockpit, name, state);
            else if (gemini)
                GeminiSwitchActions.Apply(game, cockpit, name, state);
            else if (shuttle)
                ShuttleSwitchActions.Apply(game, cockpit, name, state);
            else if (lm)
                LmSwitchActions.Apply(game, cockpit, name, state);
            else
                ApolloSwitchActions.Apply(game, cockpit, name, state);
        }
    }

    /// <summary>Les touches du DSKY 3D (poste Apollo) partent vers l'AGC émulé.</summary>
    private static void ClickDsky(Renderer renderer, Apoapsis.Game.Game game, CockpitInterior cockpit,
        DVec3 camPos, DVec3 forward, DVec3 up, double tanFov, double aspect)
    {
        // Essai automatisé : APOAPSIS_DSKY_KEYS=verb,1,6,noun,3,6,enter envoie une séquence
        // à l'AGC quelques secondes après le lancement (captures de contrôle).
        if (!_dskyScripted && game.Apollo is { } agcTest
            && Environment.GetEnvironmentVariable("APOAPSIS_DSKY_KEYS") is { Length: > 0 } script
            && Environment.TickCount64 - _dskyScriptStart > 4000)
        {
            _dskyScripted = true;
            foreach (var part in script.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var name = part.ToLowerInvariant();
                if (!Enum.TryParse<Apoapsis.Agc.DskyKey>(name switch
                    {
                        "verb" => "Verb", "noun" => "Noun", "enter" => "Enter",
                        "clear" => "Clear", "pro" => "Pro", "plus" => "Plus",
                        "minus" => "Minus", "keyrel" => "KeyRel", "reset" => "Reset",
                        _ => "D" + name,
                    }, out var scriptedKey))
                    continue;
                if (scriptedKey == Apoapsis.Agc.DskyKey.Pro)
                    agcTest.PressPro();
                else
                    agcTest.Press(scriptedKey);
            }
        }

        var leftDown = Glfw.PInvoke.GetMouseButton(renderer.Window, Glfw.Constants.GLFW_MOUSE_BUTTON_LEFT) == Glfw.Constants.GLFW_PRESS;
        var pressed = leftDown && !_dskyWasDown;
        _dskyWasDown = leftDown;
        if (!pressed || _throttleDrag || game.Apollo is null || cockpit.HasCanvas)
            return;
        if (CursorRay(renderer, forward, up, tanFov, aspect) is not { } ray)
            return;
        if (cockpit.DskyKeyAt(game.Vessel, game.VesselPosition(), camPos, ray) is not { } key)
            return;
        if (key == Apoapsis.Agc.DskyKey.Pro)
            game.Apollo.PressPro();
        else
            game.Apollo.Press(key);
    }

    /// <summary>Clic sur la poignée puis glisser : la manette suit le curseur le long de sa course.</summary>
    private static void GrabThrottle(Renderer renderer, Apoapsis.Game.Game game, CockpitInterior cockpit,
        DVec3 camPos, DVec3 forward, DVec3 up, double tanFov, double aspect)
    {
        var leftDown = Glfw.PInvoke.GetMouseButton(renderer.Window, Glfw.Constants.GLFW_MOUSE_BUTTON_LEFT) == Glfw.Constants.GLFW_PRESS;
        var hit = CursorRay(renderer, forward, up, tanFov, aspect) is { } ray
            ? cockpit.ThrottleAt(game.Vessel, game.VesselPosition(), camPos, ray)
            : null;
        if (leftDown && !_throttleWasDown && hit is { OnHandle: true })
            _throttleDrag = true;
        if (!leftDown)
            _throttleDrag = false;
        if (_throttleDrag && hit is { } h)
            game.Vessel.Throttle = Math.Clamp(h.Throttle, 0.0, 1.0);
        cockpit.ThrottleHot = _throttleDrag || hit is { OnHandle: true };
        _throttleWasDown = leftDown;
    }

    /// <summary>Rayon (repère racine) sous le curseur de la souris.</summary>
    private static readonly string? FocusPart = Environment.GetEnvironmentVariable("APOAPSIS_CAMERA_PIECE");
    private static readonly DVec3? CameraLocal =
        Environment.GetEnvironmentVariable("APOAPSIS_CAMERA_LOCAL")?.Split(',') is [var cx, var cy, var cz]
        && double.TryParse(cx, System.Globalization.CultureInfo.InvariantCulture, out var lx)
        && double.TryParse(cy, System.Globalization.CultureInfo.InvariantCulture, out var ly)
        && double.TryParse(cz, System.Globalization.CultureInfo.InvariantCulture, out var lz)
            ? new DVec3(lx, ly, lz) : null;
    private static bool _parkingBrake;
    private static bool _rightWasDown;
    private static double _rightPressX, _rightPressY;
    private static long _rightPressTime;

    private static DVec3? CursorRay(Renderer renderer, DVec3 forward, DVec3 up, double tanFov, double aspect)
    {
        var (mx, my, _) = Mouse(renderer);
        var display = ImGui.GetIO().DisplaySize;
        if (display.X <= 0f || display.Y <= 0f)
            return null;
        var nx = 2.0 * mx / display.X - 1.0;
        var ny = 2.0 * my / display.Y - 1.0;
        var right = forward.Cross(up).Normalized();
        var camUp = right.Cross(forward);
        return (forward + right * (nx * tanFov * aspect) - camUp * (ny * tanFov)).Normalized();
    }

    /// <summary>Point de l'écran (pixels ImGui) d'une direction, null si elle est derrière la caméra.</summary>
    private static float2? ScreenPoint(DVec3 direction, DVec3 forward, DVec3 up, double tanFov, double aspect)
    {
        var display = ImGui.GetIO().DisplaySize;
        var z = direction.Dot(forward);
        if (z <= 1e-3 || display.X <= 0f)
            return null;
        var right = forward.Cross(up).Normalized();
        var camUp = right.Cross(forward);
        var sx = (direction.Dot(right) / (z * tanFov * aspect) * 0.5 + 0.5) * display.X;
        var sy = (-direction.Dot(camUp) / (z * tanFov) * 0.5 + 0.5) * display.Y;
        return new float2((float)sx, (float)sy);
    }

    /// <summary>Pixel de la toile sous le curseur (rayon caméra → planche), null hors planche.</summary>
    private static float2? PanelCursor(Renderer renderer, Apoapsis.Game.Game game, CockpitInterior cockpit,
        DVec3 camPos, DVec3 forward, DVec3 up, double tanFov, double aspect)
    {
        if (CursorRay(renderer, forward, up, tanFov, aspect) is not { } ray)
            return null;
        return cockpit.PanelPixel(game.Vessel, game.VesselPosition(), camPos, ray) is { } pixel
            ? new float2(pixel.X, pixel.Y)
            : null;
    }

    // ------------------------------------------------------------------ entrées

    /// <summary>Cadre la caméra derrière les épaules à la sortie extravéhiculaire.</summary>
    /// <summary>
    /// Éditeur de pièces → « Aménager le poste » : la pièce perso seule sur le pas de tir,
    /// vue de l'intérieur, et l'éditeur de poste en mode joueur par-dessus. « Terminer »
    /// ramène à l'éditeur de pièces.
    /// </summary>
    private static void OpenPlayerDeck(Apoapsis.Game.Game game, FlightCamera camera, PartDesign design)
    {
        game.Site ??= LaunchSite.Find("kourou");
        if (!game.Launch(new Craft { Name = design.Name, Parts = [new CraftPart { PartId = design.Id }] }))
            return;
        game.View = ViewMode.Flight;
        camera.Cockpit = true;
        CockpitEditorUi.OpenForPlayer(design);
        game.CockpitPartOverride = null;
        game.RebuildCockpit(design.DeckPath);
        CockpitEditorUi.Reload3D = () => game.RebuildCockpit(design.DeckPath);
        CockpitEditorUi.Closed = () =>
        {
            camera.Cockpit = false;
            game.CockpitDeckOverride = null;
            game.RebuildCockpit();
            game.View = ViewMode.PartEditor;
        };
    }

    private static void FrameOnFoot(FlightCamera camera)
    {
        camera.Distance = 4.0;
        camera.Pitch = 0.12f;
        camera.Yaw = 0f;
        camera.Cockpit = false;
        camera.HeadYaw = camera.HeadPitch = 0.0;
    }

    private static void HandleInput(GlfwWindow window, Apoapsis.Game.Game game, MapCamera mapCamera, FlightCamera flightCamera, double dt)
    {
        var io = ImGui.GetIO();

        // Page Options : la touche suivante devient celle de la commande choisie.
        if (Controls.PollListening(window))
        {
            Down.Add(Glfw.Constants.GLFW_KEY_ESCAPE); // Échap annule sans quitter le menu
            game.Vessel.UserControl = DVec3.Zero;
            game.Vessel.Translate = DVec3.Zero;
            return;
        }

        // F1 : réglages rapides ; en mode photo, F1 rend l'interface.
        if (Edge(window, Glfw.Constants.GLFW_KEY_F1))
        {
            if (HudSettings.Photo)
                HudSettings.Photo = false;
            else
                EditorUi.ToggleDebug();
        }

        // Échap : menu principal (pause) ; depuis le menu, retour au vol en cours. Au VAB, Échap lâche la pièce.
        if (Edge(window, Glfw.Constants.GLFW_KEY_ESCAPE) && !io.WantCaptureKeyboard)
        {
            if (CockpitEditorUi.PlayerPart is not null)
            {
                // Aménagement d'un poste perso : Échap ne quitte pas l'éditeur de poste.
            }
            else if (game.View is ViewMode.Flight or ViewMode.Map)
                game.View = ViewMode.Menu;
            else if (game.View == ViewMode.PartEditor)
                MenuUi.ShowEditor(game);
            else if (game.View == ViewMode.Menu && MenuUi.FlightStarted)
                game.View = ViewMode.Flight;
        }
        if (game.View == ViewMode.Menu)
        {
            game.Vessel.UserControl = DVec3.Zero;
            game.Vessel.Translate = DVec3.Zero;
            return;
        }

        if (Edge(window, Glfw.Constants.GLFW_KEY_F2))
            MfdUi.Toggle();
        if (Edge(window, Glfw.Constants.GLFW_KEY_F3))
            SurfaceUi.Open = !SurfaceUi.Open; // fenêtre Surface : colonie, construction, réseau, trains
        if (Edge(window, Glfw.Constants.GLFW_KEY_F4))
            PilotingUi.Toggle(PilotingUi.Tab.Multiplayer);
        if (Edge(window, Glfw.Constants.GLFW_KEY_F6))
            PilotingUi.Toggle(PilotingUi.Tab.Autopilot);
        if (Edge(window, Glfw.Constants.GLFW_KEY_F7))
            PilotingUi.Toggle(PilotingUi.Tab.Missions);
        if (Edge(window, Glfw.Constants.GLFW_KEY_F8))
            ScienceUi.Open = !ScienceUi.Open;
        if (Edge(window, Glfw.Constants.GLFW_KEY_F10))
            Apoapsis.Editor.FlightUi.ShowDeckInfo = !Apoapsis.Editor.FlightUi.ShowDeckInfo;

        // Sauvegarde et chargement rapides.
        // Invité : F5 garde nos vaisseaux pour cet hôte ; pas de chargement (le monde est à l'hôte).
        if (Edge(window, Glfw.Constants.GLFW_KEY_F5))
        {
            if (game.Session is { IsHost: false } guest)
                game.SaveGuest(Apoapsis.Game.Game.GuestSavePath(guest.HostAddress));
            else
                game.QuickSave();
        }
        if (Edge(window, Glfw.Constants.GLFW_KEY_F9) && File.Exists(Apoapsis.Game.Game.QuickSavePath))
        {
            if (game.Session is { IsHost: false })
                game.Log("Chargement impossible en invité : la partie est celle de l'hôte");
            else
                game.Load(Apoapsis.Game.Game.QuickSavePath);
        }

        if (Controls.Edge(window, Command.Dsky) && !io.WantCaptureKeyboard && game.Apollo is not null)
            EditorUi.ToggleDsky();

        if (!io.WantCaptureKeyboard)
        {
            if (Controls.Edge(window, Command.Map))
                game.View = game.View == ViewMode.Map ? ViewMode.Flight : ViewMode.Map;
            // Centre de mission (U) : assis au poste FLIGHT de la salle ; U de nouveau, on se lève.
            if (Controls.Edge(window, Command.MissionControl) && game.View is ViewMode.Flight or ViewMode.Map)
            {
                if (game.CentreSeat is not null)
                    game.StandUpFromCentreDesk();
                else
                    EditorUi.OpenMissionControl(game);
            }
            if (Controls.Edge(window, Command.Kneeboard))
                KneeboardUi.Open = !KneeboardUi.Open;
            if (Controls.Edge(window, Command.CommNet) && game.View == ViewMode.Map)
                game.ShowCommNet = !game.ShowCommNet;

            // Atelier : Maj+B (B seul serre les freins, comme dans KSP) ; depuis l'atelier, B y revient.
            if (Edge(window, Glfw.Constants.GLFW_KEY_B) && (game.View == ViewMode.Vab || Held(window, Glfw.Constants.GLFW_KEY_LEFT_SHIFT)))
                game.View = game.View == ViewMode.Vab ? ViewMode.Flight : ViewMode.Vab;

            HandleWarp(window, game);
        }

        game.WalkTurn = 0.0;

        // Manette : carte (Back) et accéléré (croix haut / bas), hors saisie de texte.
        var pad = Gamepad.Read();
        if (pad is { } p && !io.WantCaptureKeyboard)
        {
            if (p.Map && game.View is ViewMode.Flight or ViewMode.Map)
                game.View = game.View == ViewMode.Map ? ViewMode.Flight : ViewMode.Map;
            if (p.WarpDown)
                game.System.WarpIndex = Math.Max(game.System.WarpIndex - 1, 0);
            if (p.WarpUp)
                game.System.WarpIndex = Math.Min(game.System.WarpIndex + 1, SolarSystem.WarpRails.Length - 1);
        }

        if (game.View is ViewMode.Vab or ViewMode.PartEditor)
        {
            game.Vessel.UserControl = DVec3.Zero;
            game.Vessel.Translate = DVec3.Zero;
            return;
        }

        // Carte, saisie de texte, ou caméra libre (ses touches de marche déplacent la caméra) : pas de commandes.
        if (io.WantCaptureKeyboard || game.View == ViewMode.Map || PhotoCamera.Active)
        {
            game.Vessel.UserControl = DVec3.Zero;
            game.Vessel.Translate = DVec3.Zero;
            game.Vessel.DriveInput = 0.0;
            return;
        }

        var v = game.Vessel;

        // Lecture d'un vol enregistré : la maquette ne se pilote pas.
        if (game.Replay is not null)
        {
            v.UserControl = DVec3.Zero;
            v.Translate = DVec3.Zero;
            if (Controls.Edge(window, Command.Cockpit))
                flightCamera.ToggleCockpit();
            if (Controls.Edge(window, Command.CameraReset))
                flightCamera.Reset();
            return;
        }

        // Sonde sans liaison avec le sol (CommNet) : plus de commandes ; seuls la vue,
        // le changement de vaisseau et le SAS (autonome) répondent.
        if (!game.CanControl)
        {
            v.UserControl = DVec3.Zero;
            v.Translate = DVec3.Zero;
            if (Edge(window, Glfw.Constants.GLFW_KEY_TAB))
                game.SwitchVessel(Held(window, Glfw.Constants.GLFW_KEY_LEFT_SHIFT) ? -1 : 1);
            if (Controls.Edge(window, Command.Sas))
                v.ToggleSas();
            if (Controls.Edge(window, Command.Cockpit))
                flightCamera.ToggleCockpit();
            if (Controls.Edge(window, Command.CameraReset))
                flightCamera.Reset();
            return;
        }

        // Rotation : W/S tangage, A/D lacet, Q/E roulis. Fusées : tangage inversé à la demande
        // du joueur ; avions : sens d'un manche (W pique, S cabre). A tourne à gauche, en vol
        // comme au sol (roues directrices).
        var plane = v.IsAircraft ? -1.0 : 1.0;
        v.UserControl = new DVec3(
            plane * ((Controls.Held(window, Command.PitchUp) ? 1.0 : 0.0) - (Controls.Held(window, Command.PitchDown) ? 1.0 : 0.0)),
            (Controls.Held(window, Command.RollRight) ? 1.0 : 0.0) - (Controls.Held(window, Command.RollLeft) ? 1.0 : 0.0),
            (Controls.Held(window, Command.YawLeft) ? 1.0 : 0.0) - (Controls.Held(window, Command.YawRight) ? 1.0 : 0.0));

        // Translation RCS : flèches (x droite, y nez, z haut).
        v.Translate = new DVec3(
            (Controls.Held(window, Command.TranslateRight) ? 1.0 : 0.0) - (Controls.Held(window, Command.TranslateLeft) ? 1.0 : 0.0),
            (Controls.Held(window, Command.TranslateForward) ? 1.0 : 0.0) - (Controls.Held(window, Command.TranslateBack) ? 1.0 : 0.0),
            (Controls.Held(window, Command.TranslateUp) ? 1.0 : 0.0) - (Controls.Held(window, Command.TranslateDown) ? 1.0 : 0.0));

        // À pied (AZERTY) : Z/S avancer/reculer, Q/D tourner, A/E pas de côté, Espace sauter ;
        // les flèches et Page↑ marchent aussi. Mêmes commandes que le vol (touches réglables).
        var onFoot = game.OnFoot;
        if (onFoot)
        {
            v.Translate = new DVec3(
                Math.Clamp(v.Translate.X + (Controls.Held(window, Command.RollRight) ? 1.0 : 0.0) - (Controls.Held(window, Command.RollLeft) ? 1.0 : 0.0), -1.0, 1.0),
                Math.Clamp(v.Translate.Y + v.UserControl.X, -1.0, 1.0),
                Controls.Held(window, Command.Stage) ? 1.0 : v.Translate.Z);
            v.UserControl = new DVec3(0.0, 0.0, v.UserControl.Z);
        }

        // Poussée : Maj/Ctrl progressif, Z pleine, X coupée.
        if (Controls.Held(window, Command.ThrottleUp))
            v.Throttle = Math.Min(1.0, v.Throttle + dt * 0.7);
        if (Controls.Held(window, Command.ThrottleDown))
            v.Throttle = Math.Max(0.0, v.Throttle - dt * 0.7);

        if (Controls.Edge(window, Command.ThrottleFull))
            v.Throttle = 1.0;
        if (Controls.Edge(window, Command.ThrottleCut))
            v.Throttle = 0.0;

        if (Controls.Edge(window, Command.Stage) && !onFoot)
            game.Stage();

        // Tab / Maj+Tab : vaisseau suivant / précédent.
        if (Edge(window, Glfw.Constants.GLFW_KEY_TAB))
            game.SwitchVessel(Held(window, Glfw.Constants.GLFW_KEY_LEFT_SHIFT) ? -1 : 1);

        // H : sortie extravéhiculaire, ou retour à bord pour un astronaute ; au centre spatial,
        // un hall à portée (sans vaisseau à bord duquel monter) ouvre sa scène.
        // (Touche lue une fois : Controls.Edge consomme l'appui.)
        var evaKey = Controls.Edge(window, Command.Eva);
        if (evaKey && game.CentreSeat is not null)
            game.StandUpFromCentreDesk();
        else if (evaKey && game.IsEva && game.CentreDeskInFront() is not null)
            game.SitAtCentreDesk();
        else if (evaKey && game.IsEva && game.BoardableShip() is null && game.NearbyElevator() is not null)
        {
            if (game.RideElevatorUp() is { Length: > 0 } why)
                game.Log(why);
        }
        else if (evaKey && game.NearbyLift() is var lift and >= 0)
            game.TakeLift((lift + 1) % Apoapsis.Game.Game.LiftStops.Length); // H : l'étage au-dessus
        else if (evaKey && game.IsEva && game.BoardableShip() is null && game.NearbyEntry() is { } entry)
            EnterScene(game, entry.Scene);
        else if (evaKey)
        {
            var deja = game.IsEva;
            if (!(game.IsEva ? game.Board() : game.StartEva()))
                game.Log(game.IsEva ? "Aucun vaisseau habité à portée" : "Personne à bord pour sortir");
            else if (!deja)
                FrameOnFoot(flightCamera);
        }

        // J : déploie le LRV replié d'un LM posé.
        // Ù : projecteurs du vaisseau (pièces « light »), allumés ou éteints.
        if (Controls.Edge(window, Command.Lights) && game.Vessel.Parts.Any(p => p.Module<LightModule>() is not null))
        {
            game.Vessel.LightsOn = !game.Vessel.LightsOn;
            game.Log(game.Vessel.LightsOn ? "Projecteurs allumés" : "Projecteurs éteints");
        }
        if (game.CanDeployRover && Controls.Edge(window, Command.Rover))
            game.DeployRover();
        // Entrée : l'étape de procédure à valider soi-même (« Fait ») est faite.
        if (Controls.Edge(window, Command.StepDone) && game.Checklist.Step is { } done
            && (done.Manual || done is { Condition: null, Plan: null, Switch: null, Button: null, Cover: null, Dsky: null, Prog: null }))
            game.Checklist.Next();

        // Astronaute au sol : P plante un drapeau, K prélève un échantillon.
        if (game.IsEva && Controls.Edge(window, Command.Flag) && !game.PlantFlag())
            game.Log("Il faut être posé au sol pour planter un drapeau");
        if (game.IsEva && Controls.Edge(window, Command.Sample))
            game.CollectSample();

        // Train (G), freins maintenus (F), roues motrices aux flèches quand le RCS est coupé.
        // À pied, G pose la caisse portée (ou la dépose dans le module proche qui l'accepte) ou ramasse celle au sol.
        if (Controls.Edge(window, Command.Gear))
        {
            if (game.IsEva && game.HeldCrate is not null)
            {
                if ((game.DepositTarget() is not null ? game.DepositCrate() : game.DropCrate()) is { Length: > 0 } why)
                    game.Log(why);
            }
            else if (game.IsEva && game.CrateWithinReach() is not null)
                game.PickUpCrate();
            else if (v.GearDown && v.IsAircraft && v.GroundedWheels > 0)
                game.Log("Train verrouillé : l'avion repose dessus"); // sécurité « poids sur les roues »
            else
                v.GearDown = !v.GearDown;
        }
        // Orbiteur : portes de soute (O) et aérofrein (L), en bascule.
        if (Controls.Edge(window, Command.BayDoors))
            (v.BayDoorsOpen, v.BayDoorsStopped) = (!v.BayDoorsOpen, false);
        if (Controls.Edge(window, Command.SpeedBrake))
            v.SpeedBrakeCommand = v.SpeedBrakeCommand > 0.0 ? 0.0 : 1.0;
        // Postcombustion des réacteurs qui en ont une.
        if (Controls.Edge(window, Command.Afterburner) && v.Parts.Any(p => p.Module<EngineModule>() is { AfterburnerThrust: > 1.0 }))
        {
            v.AfterburnerOn = !v.AfterburnerOn;
            game.Log(v.AfterburnerOn ? "Postcombustion allumée" : "Postcombustion éteinte");
        }
        // Freins : B ou F maintenus ; Alt+B serre ou desserre le frein de parc.
        if (Held(window, Glfw.Constants.GLFW_KEY_LEFT_ALT) && Edge(window, Glfw.Constants.GLFW_KEY_B))
            _parkingBrake = !_parkingBrake;
        v.Brakes = _parkingBrake || (!Held(window, Glfw.Constants.GLFW_KEY_LEFT_SHIFT) && Held(window, Glfw.Constants.GLFW_KEY_B))
                   || Controls.Held(window, Command.Brakes);
        v.DriveInput = v.RcsOn ? 0.0 : v.Translate.Y;
        // Engin au sol (rover posé sur ses roues motrices, train sur la voie) : Z/S avancent et reculent
        // comme à pied, Q/D braquent ; pas de tangage ni de roulis qui le feraient cabrer.
        var driving = !onFoot && !v.IsAircraft && (game.OnTrack(v) || (v.GroundedWheels > 0 && v.Wheels.Any(w => w.Motor > 0.0)));
        if (driving)
        {
            v.DriveInput = Math.Clamp(v.DriveInput + v.UserControl.X, -1.0, 1.0);
            v.UserControl = new DVec3(0.0, 0.0, v.UserControl.Z);
        }
        if (Controls.Edge(window, Command.Sas))
            v.ToggleSas();
        if (Controls.Edge(window, Command.Rcs))
            v.RcsOn = !v.RcsOn;
        if (Controls.Edge(window, Command.Cockpit))
            flightCamera.ToggleCockpit();
        if (Controls.Edge(window, Command.Seat) && flightCamera.Cockpit)
            game.SwapSeat();
        if (Controls.Edge(window, Command.CameraReset))
            flightCamera.Reset();

        // Manette ou joystick : ajoutés au clavier.
        if (pad is { } g)
        {
            var r = g.Rotation;
            v.UserControl = new DVec3(
                Math.Clamp(v.UserControl.X + plane * r.X, -1.0, 1.0),
                Math.Clamp(v.UserControl.Y + r.Y, -1.0, 1.0),
                Math.Clamp(v.UserControl.Z + r.Z, -1.0, 1.0));
            v.Translate = new DVec3(
                Math.Clamp(v.Translate.X + g.Translation.X, -1.0, 1.0),
                Math.Clamp(v.Translate.Y + g.Translation.Y, -1.0, 1.0),
                v.Translate.Z);
            // S'ajoute au clavier (Z/S, flèches) : recalculer d'après les seules flèches effaçait Z/S.
            v.DriveInput = Math.Clamp(v.DriveInput + (v.RcsOn ? 0.0 : g.Translation.Y) + (driving ? plane * r.X : 0.0), -1.0, 1.0);
            if (driving)
                v.UserControl = new DVec3(0.0, 0.0, v.UserControl.Z);
            v.Throttle = Math.Clamp(g.Throttle ?? v.Throttle + g.ThrottleRate * dt * 0.7, 0.0, 1.0);
            if (g.Stage)
                game.Stage();
            if (g.Sas)
                v.ToggleSas();
            if (g.Rcs)
                v.RcsOn = !v.RcsOn;
            if (g.Gear)
                v.GearDown = !v.GearDown;
            if (g.Prograde)
                v.SetSas(SasMode.Prograde);
            if (g.Retrograde)
                v.SetSas(SasMode.Retrograde);
        }

        // À pied, le lacet fait pivoter l'astronaute (Game.Walk), pas le SAS.
        // Assis à un pupitre ou en cabine d'ascenseur : on ne marche plus.
        if (game.CentreSeat is not null || game.Trip is not null)
        {
            v.Translate = DVec3.Zero;
            v.UserControl = DVec3.Zero;
        }
        game.WalkTurn = onFoot ? v.UserControl.Z : 0.0;
        // À pied, Maj (la touche des gaz) fait courir.
        game.Running = onFoot && Controls.Held(window, Command.ThrottleUp);
        if (onFoot)
            v.UserControl = DVec3.Zero;

        // Modes SAS : 1 stabilité, 2 prograde, 3 rétrograde, 4/5 radial, 6/7 normal.
        if (Controls.Edge(window, Command.SasStability)) v.SetSas(SasMode.Stability);
        if (Controls.Edge(window, Command.SasPrograde)) v.SetSas(SasMode.Prograde);
        if (Controls.Edge(window, Command.SasRetrograde)) v.SetSas(SasMode.Retrograde);
        if (Controls.Edge(window, Command.SasRadialOut)) v.SetSas(SasMode.RadialOut);
        if (Controls.Edge(window, Command.SasRadialIn)) v.SetSas(SasMode.RadialIn);
        if (Controls.Edge(window, Command.SasNormalPlus)) v.SetSas(SasMode.NormalPlus);
        if (Controls.Edge(window, Command.SasNormalMinus)) v.SetSas(SasMode.NormalMinus);

        _ = mapCamera;
    }

    private static void HandleWarp(GlfwWindow window, Apoapsis.Game.Game game)
    {
        if (Controls.Edge(window, Command.WarpDown))
            game.System.WarpIndex = Math.Max(game.System.WarpIndex - 1, 0);
        if (Controls.Edge(window, Command.WarpUp))
            game.System.WarpIndex = Math.Min(game.System.WarpIndex + 1, SolarSystem.WarpRails.Length - 1);
    }

    private static bool Held(GlfwWindow window, int key) => Controls.KeyDown(window, key);

    /// <summary>Front montant d'une touche (une seule action par appui).</summary>
    private static bool Edge(GlfwWindow window, int key)
    {
        var down = Held(window, key);
        var was = Down.Contains(key);
        if (down)
            Down.Add(key);
        else
            Down.Remove(key);
        return down && !was;
    }
}
