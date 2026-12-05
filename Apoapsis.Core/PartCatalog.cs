using System.Reflection;
using System.Text.Json;

namespace Apoapsis.Core;

/// <summary>
/// Catalogue de pièces : lit les <c>parts/*.json</c> embarqués dans l'assembly
/// (les 101 pièces du mod core du jeu Godot). Les modules inconnus sont ignorés
/// — c'est ainsi que les mods peuvent ajouter des types sans casser le jeu.
/// </summary>
public sealed class PartCatalog
{
    private readonly Dictionary<string, Part> _templates = new(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, Part> Templates => _templates;

    public IEnumerable<Part> All => _templates.Values;

    /// <summary>Catalogue embarqué dans Apoapsis.Core.</summary>
    public static PartCatalog LoadEmbedded()
    {
        var catalog = new PartCatalog();
        var asm = typeof(PartCatalog).Assembly;
        foreach (var name in asm.GetManifestResourceNames())
        {
            if (!name.Contains(".parts.", StringComparison.Ordinal) || !name.EndsWith(".json", StringComparison.Ordinal))
                continue;
            using var stream = asm.GetManifestResourceStream(name);
            if (stream is null)
                continue;
            using var reader = new StreamReader(stream);
            var part = ParsePart(reader.ReadToEnd());
            if (part is not null)
                catalog._templates[part.Id] = part;
        }

        // Depuis les sources : les fichiers du dépôt priment, pour que l'éditeur de poste
        // puisse rattacher une planche à une pièce sans recompiler.
        // Sources du dépôt, trouvées en remontant depuis l'exécutable (et non depuis le
        // répertoire courant, qui change selon le lancement).
        var source = SourceDirectory();
        if (source is { Length: > 0 })
        {
            foreach (var file in Directory.EnumerateFiles(source, "*.json"))
            {
                try
                {
                    if (ParsePart(File.ReadAllText(file)) is { } fromDisk)
                        catalog._templates[fromDisk.Id] = fromDisk;
                }
                catch (IOException)
                {
                    // Fichier en cours d'écriture : on garde la version compilée.
                }
            }
        }
        return catalog;
    }

    /// <summary>Catalogue depuis un répertoire (outils, tests, mods).</summary>
    public static PartCatalog LoadFromDirectory(string dir)
    {
        var catalog = new PartCatalog();
        if (!Directory.Exists(dir))
            return catalog;
        foreach (var file in Directory.EnumerateFiles(dir, "*.json"))
        {
            var part = ParsePart(File.ReadAllText(file));
            if (part is not null)
                catalog._templates[part.Id] = part;
        }
        return catalog;
    }

    /// <summary>Dossier des pièces du dépôt, trouvé depuis l'exécutable ou le lancement.</summary>
    public static string? SourceDirectory()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "Apoapsis.Core", "Data", "parts");
            if (Directory.Exists(candidate))
                return candidate;
        }
        var fromCwd = Path.Combine(Directory.GetCurrentDirectory(), "Apoapsis.Core", "Data", "parts");
        return Directory.Exists(fromCwd) ? fromCwd : null;
    }

    /// <summary>
    /// Ajoute les pièces du joueur (<see cref="PartDesign.Folder"/>) : seulement des pièces perso
    /// (identifiant perso_…), qui ne peuvent donc jamais remplacer une pièce du jeu.
    /// </summary>
    public PartCatalog WithCustom(string? folder = null)
    {
        folder ??= PartDesign.Folder;
        if (!Directory.Exists(folder))
            return this;
        foreach (var file in Directory.EnumerateFiles(folder, PartDesign.Prefix + "*.json"))
        {
            try
            {
                // Refaite depuis son dessin : une pièce enregistrée par une version plus ancienne
                // gagne ce que l'éditeur sait faire depuis (ergols typés…).
                var text = File.ReadAllText(file);
                if (PartDesign.FromJson(text) is { } design)
                    text = design.ToJsonText();
                if (ParsePart(text) is { } part)
                    Put(part);
            }
            catch (IOException)
            {
            }
        }
        return this;
    }

    /// <summary>Ajoute ou remplace une pièce perso (refusé pour une pièce du jeu).</summary>
    public bool Put(Part part)
    {
        if (!part.Id.StartsWith(PartDesign.Prefix, StringComparison.Ordinal))
            return false;
        part.Custom = true;
        part.Category = PartDesign.Category;
        _templates[part.Id] = part;
        return true;
    }

    /// <summary>
    /// Définitions des pièces perso utilisées par ces pièces (une par identifiant), à embarquer
    /// dans un plan, une sauvegarde ou un message réseau ; null s'il n'y en a pas.
    /// </summary>
    public static System.Text.Json.Nodes.JsonArray? Embedded(IEnumerable<Part> parts)
    {
        var defs = parts.Where(p => p.Custom && p.SourceJson is not null).DistinctBy(p => p.Id)
            .Select(p => System.Text.Json.Nodes.JsonNode.Parse(p.SourceJson!)).OfType<System.Text.Json.Nodes.JsonObject>()
            .Select(o => (System.Text.Json.Nodes.JsonNode)WithDeck(o)).ToArray();
        return defs.Length == 0 ? null : new System.Text.Json.Nodes.JsonArray(defs);
    }

    /// <summary>Planche perso/… déclarée par le module cockpit d'une définition de pièce.</summary>
    private static string? DeckOf(System.Text.Json.Nodes.JsonObject def) =>
        (def["modules"] as System.Text.Json.Nodes.JsonArray ?? []).OfType<System.Text.Json.Nodes.JsonObject>()
            .Where(m => (string?)m["type"] == "cockpit").Select(m => (string?)m["deck"])
            .FirstOrDefault(d => d is not null && CockpitDeck.IsPlayerDeck(d));

    /// <summary>Joint à la définition le poste aménagé (« poste ») qu'elle déclare, s'il existe.</summary>
    private static System.Text.Json.Nodes.JsonObject WithDeck(System.Text.Json.Nodes.JsonObject def)
    {
        def.Remove("poste");
        if (DeckOf(def) is { } id && CockpitDeck.PlayerDeckJson(id) is { } text
            && System.Text.Json.Nodes.JsonNode.Parse(text) is System.Text.Json.Nodes.JsonObject deck)
            def["poste"] = deck;
        return def;
    }

    /// <summary>
    /// Pièces perso embarquées (plan, sauvegarde, vaisseau d'un autre joueur) : ajoutées au
    /// catalogue quand on ne les a pas ; une pièce qu'on a déjà garde notre version.
    /// </summary>
    public int Embed(System.Text.Json.Nodes.JsonNode? defs)
    {
        var added = 0;
        foreach (var def in (defs as System.Text.Json.Nodes.JsonArray ?? []).OfType<System.Text.Json.Nodes.JsonObject>())
        {
            if ((string?)def["id"] is not { } id || !id.StartsWith(PartDesign.Prefix, StringComparison.Ordinal) || Template(id) is not null)
                continue;
            if (def["poste"] is System.Text.Json.Nodes.JsonObject deck && DeckOf(def) is { } deckId)
            {
                deck = (System.Text.Json.Nodes.JsonObject)deck.DeepClone();
                deck["id"] = deckId;
                CockpitDeck.Receive(deck.ToJsonString());
            }
            if (ParsePart(def.ToJsonString()) is { } part && Put(part))
                added++;
        }
        return added;
    }

    /// <summary>Retire une pièce perso du catalogue.</summary>
    public bool Remove(string id) => id.StartsWith(PartDesign.Prefix, StringComparison.Ordinal) && _templates.Remove(id);

    public Part? Template(string id) => _templates.GetValueOrDefault(id);

    /// <summary>Instancie une pièce (réservoirs pleins). Null si l'id est inconnu.</summary>
    public Part? Create(string id) => Template(id)?.Clone();

    /// <summary>Pièces utilisables dans l'atelier simplifié (pas de radial).</summary>
    public IEnumerable<Part> StackParts =>
        _templates.Values.Where(p => !p.Radial && p.Category != "Colonie")
            .OrderBy(p => p.Category).ThenBy(p => p.Name);

    public static Part? ParsePart(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            var part = new Part
            {
                Id = Str(r, "id", ""),
                // La police de l'interface est Latin-1 : pas de « œ ».
                Name = Latin1(Str(r, "name", "Pièce")),
                Category = Latin1(Str(r, "category", "Divers")),
                Description = Latin1(Str(r, "description", "")),
                DryMass = Num(r, "mass", 100.0),
                Height = Num(r, "height", 1.0),
                Radius = Num(r, "radius", 0.5),
                RadiusTop = Num(r, "radius_top", Num(r, "radius", 0.5)),
                Shape = Str(r, "shape", "cylinder"),
                Radial = Bool(r, "radial", false),
                Drag = Num(r, "drag", 0.5),
                DragBase = Num(r, "drag_base", 0.9),
                DragSide = Num(r, "drag_side", 0.8),
                BluntOffset = Num(r, "blunt_offset", 0.0),
                LiftToDrag = Num(r, "lift_to_drag", Vessel.CapsuleLiftToDrag),
                MaxTemp = Num(r, "max_temp", 1300.0),
                SkinMass = Num(r, "skin_mass", 15.0),
                CrashTolerance = Num(r, "crash_tolerance", 8.0),
                Leg = Bool(r, "leg", false),
                Pattern = Str(r, "pattern", ""),
                Options = r.TryGetProperty("options", out var options) && options.ValueKind == JsonValueKind.Object
                    ? options.EnumerateObject().Where(o => o.Value.ValueKind == JsonValueKind.Number)
                        .ToDictionary(o => o.Name, o => o.Value.GetDouble())
                    : [],
                Profile = Str(r, "profile", ""),
                Metallic = Num(r, "metallic", 0.2),
                TipChord = Num(r, "tip_chord", -1.0),
                Sweep = Num(r, "sweep", 0.0),
                CrewCapacity = (int)Num(r, "crew_capacity", 0.0),
                Crew = (int)Num(r, "crew_start", Num(r, "crew_capacity", 0.0)),
            };
            if (r.TryGetProperty("radial_profile", out var radialProfile) && radialProfile.ValueKind == JsonValueKind.Array)
                foreach (var point in radialProfile.EnumerateArray())
                    if (point.ValueKind == JsonValueKind.Array && point.GetArrayLength() >= 2
                        && point[0].TryGetDouble(out var radius) && point[1].TryGetDouble(out var height)
                        && double.IsFinite(radius) && double.IsFinite(height))
                        part.RadialProfile.Add((Math.Max(0.0, radius), Math.Clamp(height, -0.5, 0.5)));
            if (r.TryGetProperty("model", out var model) && model.ValueKind == JsonValueKind.Object)
            {
                part.ModelFile = Str(model, "file", "");
                if (model.TryGetProperty("scale", out var scale))
                {
                    part.ModelScale = scale.ValueKind switch
                    {
                        JsonValueKind.Array when scale.GetArrayLength() >= 3 =>
                            new DVec3(scale[0].GetDouble(), scale[1].GetDouble(), scale[2].GetDouble()),
                        JsonValueKind.Number => new DVec3(scale.GetDouble(), scale.GetDouble(), scale.GetDouble()),
                        _ => DVec3.One,
                    };
                }
                if (model.TryGetProperty("axes", out var axes) && axes.ValueKind == JsonValueKind.Array && axes.GetArrayLength() == 3)
                    part.ModelAxes = ModelAxes([.. axes.EnumerateArray().Select(a => a.GetString() ?? "")]);
                if (model.TryGetProperty("clip", out var clip) && clip.ValueKind == JsonValueKind.Array && clip.GetArrayLength() == 2)
                    part.ModelClip = (clip[0].GetDouble(), clip[1].GetDouble());
                if (model.TryGetProperty("nodes", out var modelNodes) && modelNodes.ValueKind == JsonValueKind.Array)
                    part.ModelNodes = [.. modelNodes.EnumerateArray().Select(n => n.GetString() ?? "").Where(n => n.Length > 0)];
                if (model.TryGetProperty("offset", out var offset) && offset.ValueKind == JsonValueKind.Array && offset.GetArrayLength() >= 3)
                    part.ModelOffset = new DVec3(offset[0].GetDouble(), offset[1].GetDouble(), offset[2].GetDouble());
                if (model.TryGetProperty("attach", out var attach) && attach.ValueKind == JsonValueKind.Array)
                    foreach (var a in attach.EnumerateArray())
                    {
                        // Points [x, y, z] ou [x, y, z, lacet en degrés].
                        var at = a.TryGetProperty("at", out var pts) && pts.ValueKind == JsonValueKind.Array
                            ? pts.EnumerateArray().Where(q => q.ValueKind == JsonValueKind.Array && q.GetArrayLength() >= 3)
                                .Select(q => (new DVec3(q[0].GetDouble(), q[1].GetDouble(), q[2].GetDouble()),
                                    q.GetArrayLength() >= 4 ? q[3].GetDouble() : 0.0)).ToList()
                            : [];
                        var replaces = a.TryGetProperty("replaces", out var rs) && rs.ValueKind == JsonValueKind.Array
                            ? rs.EnumerateArray().Select(n => n.GetString() ?? "").Where(n => n.Length > 0).ToArray()
                            : [];
                        var file = Str(a, "file", "");
                        if (file.Length > 0 && at.Count > 0)
                            part.ModelAttachments.Add(new ModelAttachment(file, replaces, at, Num(a, "scale", 1.0)));
                    }
                if (model.TryGetProperty("joints", out var joints) && joints.ValueKind == JsonValueKind.Array)
                    foreach (var j in joints.EnumerateArray())
                    {
                        // Butées en degrés [min, max] ; absentes : tour complet.
                        static double Limit(JsonElement o, string key, int i) =>
                            o.TryGetProperty(key, out var a) && a.ValueKind == JsonValueKind.Array && a.GetArrayLength() == 2
                                ? a[i].GetDouble() * Math.PI / 180.0
                                : i == 0 ? -Math.PI : Math.PI;
                        // Plage du signal [début, fin] qui mène la charnière de 0 à son angle.
                        static double Range(JsonElement o, int i) =>
                            o.TryGetProperty("range", out var a) && a.ValueKind == JsonValueKind.Array && a.GetArrayLength() == 2
                                ? a[i].GetDouble()
                                : i;
                        static DVec3 Vec(JsonElement o, string key) =>
                            o.TryGetProperty(key, out var a) && a.ValueKind == JsonValueKind.Array && a.GetArrayLength() >= 3
                                ? new DVec3(a[0].GetDouble(), a[1].GetDouble(), a[2].GetDouble())
                                : DVec3.Zero;
                        var nodes = j.TryGetProperty("nodes", out var ns) && ns.ValueKind == JsonValueKind.Array
                            ? ns.EnumerateArray().Select(n => n.GetString() ?? "").Where(n => n.Length > 0).ToArray()
                            : [];
                        if (nodes.Length > 0)
                            part.ModelJoints.Add(new ModelJoint(Str(j, "kind", "gimbal"), nodes, Str(j, "pivot", nodes[0]),
                                Vec(j, "axis"), Vec(j, "stowed"), Num(j, "seconds", 5.0),
                                Vec(j, "axis2"), Vec(j, "boresight"), (int)Num(j, "parent", -1.0),
                                Limit(j, "yaw_limits", 0), Limit(j, "yaw_limits", 1),
                                Limit(j, "pitch_limits", 0), Limit(j, "pitch_limits", 1),
                                Str(j, "signal", ""), Range(j, 0), Range(j, 1),
                                Num(j, "angle", 0.0) * Math.PI / 180.0, Bool(j, "reverse", false)));
                    }
            }
            if (r.TryGetProperty("model_cut", out var cut) && cut.ValueKind == JsonValueKind.Object
                && cut.TryGetProperty("box", out var box) && box.GetArrayLength() == 6)
            {
                DVec3 V(JsonElement a, int i) => new(a[i].GetDouble(), a[i + 1].GetDouble(), a[i + 2].GetDouble());
                if (cut.TryGetProperty("hinge", out var hinge) && hinge.ValueKind == JsonValueKind.Array
                    && hinge.GetArrayLength() == 6)
                    part.ModelCut = new SurfaceCut(Str(cut, "host", ""), V(box, 0), V(box, 3), V(hinge, 0), V(hinge, 3));
            }
            part.Custom = Bool(r, "custom", false);
            if (part.Custom)
                part.SourceJson = json;
            part.Flatten = Math.Clamp(Num(r, "flatten", 1.0), 0.3, 1.0);
            part.Plate = Num(r, "plate", 0.0);
            if (r.TryGetProperty("canopy", out var canopy) && canopy.ValueKind == JsonValueKind.Array && canopy.GetArrayLength() >= 3)
                part.Canopy = (canopy[0].GetDouble(), canopy[1].GetDouble(), canopy[2].GetDouble());
            part.Hidden = Bool(r, "hidden", false);
            part.Shroud = Bool(r, "shroud", false);
            part.HideRetracted = Bool(r, "hide_retracted", false);
            part.SpeedBrake = Bool(r, "speedbrake", false);
            part.Cost = Num(r, "cost", 0.0);
            if (r.TryGetProperty("nozzles", out var nozzles) && nozzles.ValueKind == JsonValueKind.Array)
                foreach (var n in nozzles.EnumerateArray())
                    if (n.ValueKind == JsonValueKind.Array && n.GetArrayLength() >= 4)
                        part.Nozzles.Add((new DVec3(n[0].GetDouble(), n[1].GetDouble(), n[2].GetDouble()), n[3].GetDouble()));
            if (r.TryGetProperty("accent", out var accent) && accent.ValueKind == JsonValueKind.Array && accent.GetArrayLength() >= 3)
                (part.Ar, part.Ag, part.Ab) = ((float)accent[0].GetDouble(), (float)accent[1].GetDouble(), (float)accent[2].GetDouble());

            if (r.TryGetProperty("size", out var size) && size.ValueKind == JsonValueKind.Array && size.GetArrayLength() >= 3)
            {
                part.SizeX = size[0].GetDouble();
                part.SizeY = size[1].GetDouble();
                part.SizeZ = size[2].GetDouble();
                if (part.Shape is "box" or "wing")
                {
                    part.Height = part.SizeY;
                    part.Radius = Math.Max(part.SizeX, part.SizeZ) * 0.5;
                    part.RadiusTop = part.Radius;
                }
            }

            if (r.TryGetProperty("color", out var color) && color.ValueKind == JsonValueKind.Array && color.GetArrayLength() >= 3)
            {
                part.Cr = (float)color[0].GetDouble();
                part.Cg = (float)color[1].GetDouble();
                part.Cb = (float)color[2].GetDouble();
            }

            if (r.TryGetProperty("modules", out var modules) && modules.ValueKind == JsonValueKind.Array)
            {
                var list = new List<PartModule>();
                foreach (var m in modules.EnumerateArray())
                {
                    var mod = ParseModule(m);
                    if (mod is null)
                        continue;
                    mod.Config = m.Clone();
                    list.Add(mod);
                }
                part.Modules = list.ToArray();
            }

            if (part.Id.Length == 0)
                return null;

            // Les JSON sans dimensions (structures) restent affichables.
            if (part.Height <= 0.0)
                part.Height = 1.0;
            if (part.Radius <= 0.0)
                part.Radius = 0.5;
            if (part.RadiusTop <= 0.0)
                part.RadiusTop = part.Radius;

            // Réserves de vie d'office pour les postes habités (pas le scaphandre).
            if (part.CrewCapacity > 0 && part.Id != "astronaute")
                part.Modules = [.. part.Modules, LifeSupportModule.ForDays(part.CrewCapacity * Num(r, "life_support_days", 14.0))];
            return part;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static PartModule? ParseModule(JsonElement m)
    {
        var type = Str(m, "type", "");
        switch (type)
        {
            case "tank":
            {
                var t = new TankModule
                {
                    Capacity = Num(m, "propellant", 1000.0),
                    Fuel = Str(m, "fuel", ""),
                };
                t.Amount = Num(m, "amount", t.Capacity);
                return t;
            }
            case "engine":
            {
                var e = new EngineModule
                {
                    ThrustVac = Num(m, "thrust_vac", 100.0) * 1000.0,
                    IspVac = Num(m, "isp_vac", 300.0),
                    Gimbal = Num(m, "gimbal", 4.0) * Math.PI / 180.0,
                    MinThrottle = Num(m, "min_throttle", 0.0),
                    Solid = Bool(m, "solid", false),
                    AirBreathing = Bool(m, "air_breathing", false),
                    MaxMach = Num(m, "max_mach", 0.0),
                    Spool = Num(m, "spool", 1.0),
                    BurnTime = Num(m, "burn_time", 0.0),
                    Fuel = Str(m, "fuel", ""),
                    Plume = Str(m, "plume", ""),
                };
                e.IspSl = Num(m, "isp_sl", e.IspVac * 0.85);
                e.IntakeNeed = Num(m, "intake_need", e.ThrustVac / 1000.0 * 0.005);
                if (e.AirBreathing)
                {
                    e.Gimbal = Num(m, "gimbal", 0.0) * Math.PI / 180.0;
                    if (e.Fuel.Length == 0)
                        e.Fuel = TankModule.Kerosene; // un réacteur brûle du kérosène, l'oxygène vient de l'air
                    e.AfterburnerThrust = Num(m, "afterburner", 0.0);
                    e.AfterburnerIsp = Num(m, "afterburner_isp", e.IspVac * 0.5);
                    // Moteur combiné : la fusée de l'autre mode (oxydant embarqué).
                    if (Num(m, "rocket_thrust", 0.0) > 0.0)
                    {
                        e.Combined = true;
                        e.OtherThrust = Num(m, "rocket_thrust", 0.0) * 1000.0;
                        e.OtherIspVac = Num(m, "rocket_isp_vac", 330.0);
                        e.OtherIspSl = Num(m, "rocket_isp_sl", e.OtherIspVac * 0.85);
                        e.OtherGimbal = Num(m, "rocket_gimbal", 4.0) * Math.PI / 180.0;
                        e.OtherFuel = Str(m, "rocket_fuel", "kerolox");
                    }
                }
                return e;
            }
            case "command":
            case "reaction_wheel":
            {
                var c = new CommandModule(type)
                {
                    Torque = Num(m, "torque", 20.0) * 1000.0,
                };
                return c;
            }
            case "rcs":
            {
                var r = new RcsModule
                {
                    Thrust = Num(m, "thrust", 0.45) * 1000.0,
                    Isp = Num(m, "isp", 230.0),
                    Capacity = Num(m, "propellant", 40.0),
                };
                r.Amount = Num(m, "amount", r.Capacity);
                return r;
            }
            case "fairing":
            {
                return new FairingModule
                {
                    Margin = Num(m, "margin", 0.15),
                    ArealMass = Num(m, "areal_mass", 7.0),
                };
            }
            case "decoupler":
            {
                return new DecouplerModule
                {
                    Impulse = Num(m, "impulse", 2000.0),
                    BaseImpulse = Num(m, "impulse", 2000.0),
                    Crossfeed = Bool(m, "crossfeed", false),
                    Jettison = Bool(m, "jettison", false),
                };
            }
            case "aero_surface":
            {
                return new AeroSurfaceModule
                {
                    Chord = Num(m, "chord", 2.0),
                    Span = Num(m, "span", 1.0),
                    MaxDeflection = Num(m, "control", 0.0) * Math.PI / 180.0,
                };
            }
            case "wheel":
            {
                return new WheelModule
                {
                    WheelRadius = Num(m, "radius", 0.4),
                    Strut = Num(m, "strut", 1.0),
                    Steer = Num(m, "steer", 0.0) * Math.PI / 180.0,
                    Brake = Bool(m, "brake", true),
                    Friction = Num(m, "friction", 0.9),
                    Motor = Num(m, "motor", 0.0) * 1000.0,
                    MaxDriveSpeed = Num(m, "max_speed", 25.0),
                };
            }
            case "parachute":
            {
                return new ParachuteModule
                {
                    Area = Num(m, "area", 450.0),
                    DrogueArea = Num(m, "drogue_area", 25.0),
                    Cd = Num(m, "cd", 1.2),
                    MinPressure = Num(m, "min_pressure", 0.04),
                    MaxSpeed = Num(m, "max_speed", 260.0),
                    DeployAltitude = Num(m, "deploy_altitude", 1500.0),
                };
            }
            case "cockpit":
            {
                var c = new CockpitModule
                {
                    Seats = (int)Num(m, "seats", 3),
                    TopWindow = Num(m, "top_window", 0.22),
                    Style = Str(m, "style", ""),
                    Deck = Str(m, "deck", ""),
                    Interior = Str(m, "interior", ""),
                    Draw = Num(m, "draw", 0.0),
                };
                if (Vec(m, "eye") is { } eye)
                {
                    c.Eye = eye;
                    c.EyeSet = true;
                }
                if (Vec(m, "look") is { } look)
                    c.Look = look.Normalized();
                if (Vec(m, "up") is { } up)
                    c.Up = up.Normalized();
                if (m.TryGetProperty("windows", out var windows) && windows.ValueKind == JsonValueKind.Array)
                {
                    c.Windows = windows.EnumerateArray()
                        .Where(w => w.ValueKind == JsonValueKind.Array && w.GetArrayLength() >= 4)
                        .Select(w => (w[0].GetDouble(), w[1].GetDouble(), (int)w[2].GetDouble(), (int)w[3].GetDouble()))
                        .ToArray();
                }
                return c;
            }
            case "docking_port":
            {
                return new DockingPortModule
                {
                    CaptureRange = Num(m, "capture_range", 0.35),
                    CaptureAngle = Num(m, "capture_angle", 15.0) * Math.PI / 180.0,
                    CaptureSpeed = Num(m, "capture_speed", 1.0),
                    Align = Bool(m, "align", false),
                };
            }
            case "heatshield":
            {
                var h = new HeatshieldModule
                {
                    Capacity = Num(m, "ablator", 500.0),
                    AblateTemp = Num(m, "ablate_temp", 700.0),
                    HeatOfAblation = Num(m, "heat_of_ablation", 3.0e7),
                };
                h.Ablator = Num(m, "amount", h.Capacity);
                return h;
            }
            case "storage":
            {
                var s = new StorageModule
                {
                    Kind = Str(m, "resource", "brut") is "minerai" ? "brut" : Str(m, "resource", "brut"),
                    Capacity = Num(m, "capacity", 1000.0),
                };
                if (Bool(m, "full", false) && s.Kind != "brut")
                    s.Contents[s.Kind] = s.Capacity; // livré plein (réservoirs de vie)
                return s;
            }
            case "drill":
                return new DrillModule { Rate = Num(m, "rate", 2000.0) / 3600.0 };
            case "converter":
                return new ConverterModule
                {
                    Inputs = ColonyEconomy.PerHour(m, "inputs"),
                    Outputs = ColonyEconomy.PerHour(m, "outputs"),
                    PowerOutput = Num(m, "power", 0.0),
                    OnDemand = Bool(m, "on_demand", false),
                    Air = Bool(m, "air", false),
                };
            case "antenna":
                return new AntennaModule { Power = Num(m, "power", 2e6), Relay = Bool(m, "relay", false) };
            case "intake":
                return new IntakeModule { Area = Num(m, "area", 0.3), MaxMach = Num(m, "max_mach", 0.0) };
            case "science":
                return new ScienceModule { Instrument = Str(m, "instrument", "thermometre") };
            case "recycler":
                return new RecyclerModule
                {
                    WaterRecovery = Num(m, "water_recovery", 0.9),
                    OxygenRecovery = Num(m, "oxygen_recovery", 0.5),
                    Power = Num(m, "power", 1500.0),
                };
            case "suit":
            {
                var suit = new SuitModule { Capacity = Num(m, "oxygen_hours", 7.0) * 3600.0 };
                suit.Oxygen = suit.Capacity;
                return suit;
            }
            case "battery":
            {
                var b = new BatteryModule { Capacity = Num(m, "capacity", 1000.0) };
                b.Stored = b.Capacity;
                return b;
            }
            case "solar":
                return new SolarModule { Power = Num(m, "power", 1000.0), Constant = Bool(m, "constant", false) };
            case "colony_core":
                return new ColonyCoreModule();
            case "mass_driver":
                return new MassDriverModule
                {
                    Rate = Num(m, "rate", 1000.0) / 3600.0, Power = Num(m, "power", 50_000.0), Down = Str(m, "toward", "orbite") == "sol",
                    Elevator = Bool(m, "elevator", false),
                };
            case "crane":
                return new CraneModule
                {
                    Capacity = Num(m, "capacity", 4000.0),
                    Reach = Num(m, "reach", 8.0),
                    Hook = Vec(m, "hook") ?? new DVec3(0.0, 0.0, 3.0),
                };
            case "train":
                return new TrainModule
                {
                    MaxSpeed = Num(m, "max_speed", 20.0), Acceleration = Num(m, "acceleration", 0.5),
                    Force = Num(m, "force", 30_000.0), BrakeForce = Num(m, "brake_force", 60_000.0),
                    ReservePower = Num(m, "reserve_power", 5_000.0),
                };
            case "shipyard":
            case "launch_pad":
            case "scanner":
            case "rail_station":
            case "depot":
            case "shelter":
            case "dome":
                return new FlagModule(type);
            case "light": // projecteur : éclaire la nuit (Game.ColonyLights), touche Ù
                return new LightModule(Num(m, "range", 150.0), Num(m, "angle", 28.0));
            default:
                // cockpit, aero_surface, parachute, docking, colonie…
                // reconnus plus tard (étape 4+) : on les ignore proprement.
                return null;
        }
    }

    internal static DVec3? Vec(JsonElement r, string key) =>
        r.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Array && v.GetArrayLength() >= 3
            ? new DVec3(v[0].GetDouble(), v[1].GetDouble(), v[2].GetDouble())
            : null;

    internal static string Str(JsonElement r, string key, string fallback) =>
        r.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? fallback : fallback;

    internal static double Num(JsonElement r, string key, double fallback) =>
        r.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : fallback;

    internal static bool Bool(JsonElement r, string key, bool fallback) =>
        r.TryGetProperty(key, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? v.GetBoolean()
            : fallback;

    /// <summary>Remplace les caractères hors Latin-1 courants (œ, Œ, tirets longs, guillemets typographiques).</summary>
    public static string Latin1(string text) => text
        .Replace("œ", "oe").Replace("Œ", "OE").Replace("—", "-").Replace("–", "-")
        .Replace("’", "'").Replace("…", "...").Replace("→", "->");

    /// <summary>Axes d'un modèle : images des axes X, Y, Z du fichier dans la pièce (« Y », « -X », « Z »…).</summary>
    public static DQuat ModelAxes(string[] images)
    {
        static DVec3 Axis(string s) => s.Trim().ToUpperInvariant() switch
        {
            "X" or "+X" => DVec3.UnitX, "-X" => -DVec3.UnitX,
            "Y" or "+Y" => DVec3.UnitY, "-Y" => -DVec3.UnitY,
            "Z" or "+Z" => DVec3.UnitZ, "-Z" => -DVec3.UnitZ,
            _ => DVec3.Zero,
        };
        return DQuat.FromBasis(Axis(images[0]), Axis(images[1]), Axis(images[2]));
    }
}
