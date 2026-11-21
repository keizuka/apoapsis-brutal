using System.Text.Json.Nodes;

namespace Apoapsis.Core;

/// <summary>
/// Instantané d'un vaisseau pour la sauvegarde : état orbital et d'attitude, et
/// chaque pièce avec sa position exacte, son arbre, son étage et l'état de ses
/// modules (ergols, moteurs, découpleurs, parachutes, bouclier, ports, train).
/// </summary>
public static class VesselSnapshot
{
    public static JsonObject ToJson(Vessel v)
    {
        var parts = new JsonArray();
        foreach (var p in v.Parts)
        {
            var modules = new JsonObject();
            foreach (var m in p.Modules)
            {
                switch (m)
                {
                    case TankModule t: modules["tank"] = t.Amount; break;
                    case RcsModule r: modules["rcs"] = r.Amount; break;
                    case EngineModule e:
                        modules["engine"] = e.Active;
                        if (e.BurnTime > 0.0)
                            modules["burned"] = e.Burned;
                        break;
                    case DecouplerModule d: modules["decoupler"] = d.Fired; break;
                    case ParachuteModule c: modules["parachute"] = new JsonObject { ["state"] = (int)c.State, ["opening"] = c.Opening }; break;
                    case HeatshieldModule h: modules["heatshield"] = h.Ablator; break;
                    case WheelModule w: modules["wheel"] = w.Extension; break;
                    case StorageModule st:
                        modules["storage"] = new JsonObject(st.Contents.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value)));
                        break;
                    case DrillModule dr:
                        modules["drill"] = new JsonObject { ["on"] = dr.On, ["dug"] = dr.Dug, ["hole"] = dr.HoleRadius, ["extracted"] = dr.Extracted, ["wear"] = dr.Wear, ["broken"] = dr.Broken };
                        break;
                    case ConverterModule cv:
                        modules["converter"] = cv.On;
                        modules["converter_wear"] = cv.Wear;
                        modules["converter_broken"] = cv.Broken;
                        break;
                    case BatteryModule bt:
                        modules["battery"] = bt.Stored;
                        break;
                    case TrainModule tr:
                        modules["train_wear"] = tr.Wear;
                        modules["train_broken"] = tr.Broken;
                        if (!double.IsNaN(tr.RescueUt))
                            modules["train_rescue"] = tr.RescueUt;
                        break;
                    case SuitModule su:
                        modules["oxygen"] = su.Oxygen;
                        break;
                    case LifeSupportModule ls:
                        modules["life"] = new JsonArray(ls.Oxygen, ls.Water, ls.Food, ls.Co2);
                        break;
                    case ColonyCoreModule cc:
                        modules["colony"] = new JsonObject { ["founded"] = cc.Founded, ["name"] = cc.ColonyName, ["ut"] = cc.FoundedUt };
                        break;
                    case FairingModule f:
                        var fairing = new JsonObject { ["deployed"] = f.Deployed, ["half"] = f.Half };
                        if (f.Half != 0)
                        {
                            // Demi-coque larguée : son profil ne se recalcule pas, on le garde.
                            fairing["mass"] = f.ShellMass;
                            fairing["profile"] = new JsonArray(f.Profile.Select(q => (JsonNode)new JsonArray(q.R, q.Y)).ToArray());
                        }
                        modules["fairing"] = fairing;
                        break;
                    case DockingPortModule dp when dp.DockedTo is { } other:
                        modules["docked"] = v.Parts.IndexOf(other);
                        break;
                }
            }

            parts.Add(new JsonObject
            {
                ["part"] = p.Id,
                ["pos"] = Vec(p.Position),
                ["rot"] = Quat(p.Rotation),
                ["parent"] = p.Parent is null ? -1 : v.Parts.IndexOf(p.Parent),
                ["stage"] = p.Stage,
                ["temp"] = Math.Round(p.Temperature, 2),
                ["origin"] = p.OriginOwner,
                ["crew"] = p.Crew,
                ["tweaks"] = new JsonObject(Tweaks.Snapshot(p).Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value))),
                ["modules"] = modules,
            });
        }

        return new JsonObject
        {
            ["name"] = v.Name,
            ["id"] = v.Id,
            ["owner"] = v.Owner,
            ["lineage"] = v.Lineage,
            ["body"] = v.RefBody.Id,
            ["debris"] = v.IsDebris,
            ["ut"] = v.Ut,
            ["position"] = Vec(v.Position),
            ["velocity"] = Vec(v.Velocity),
            ["attitude"] = Quat(v.Attitude),
            ["angular"] = Vec(v.AngularVelocity),
            ["current_stage"] = v.CurrentStage,
            ["throttle"] = v.Throttle,
            ["sas"] = v.SasOn,
            ["sas_mode"] = v.SasMode.ToString(),
            ["rcs"] = v.RcsOn,
            ["gear"] = v.GearDown,
            ["lights"] = v.LightsOn,
            ["landed"] = v.Landed,
            ["crashed"] = v.Crashed,
            ["parts"] = parts,
            ["custom_parts"] = PartCatalog.Embedded(v.Parts),
            ["samples"] = new JsonArray([.. v.Samples.Select(s => (JsonNode)s)]),
            ["science"] = new JsonArray([.. v.ScienceData.Select(s => (JsonNode)s)]),
        };
    }

    /// <summary>Reconstruit un vaisseau ; null si une pièce est inconnue du catalogue.</summary>
    public static Vessel? FromJson(JsonObject o, PartCatalog catalog, SolarSystem system)
    {
        if (system.GetBody((string?)o["body"] ?? "") is not { } body)
            return null;
        catalog.Embed(o["custom_parts"]);

        var v = new Vessel
        {
            Name = (string?)o["name"] ?? "Vaisseau",
            Id = (string?)o["id"] ?? Guid.NewGuid().ToString("N"),
            Owner = (string?)o["owner"],
            Lineage = (string?)o["lineage"],
            RefBody = body,
            IsDebris = (bool?)o["debris"] ?? false,
            Ut = (double?)o["ut"] ?? system.Ut,
            Position = ReadVec(o["position"]),
            Velocity = ReadVec(o["velocity"]),
            Attitude = ReadQuat(o["attitude"]),
            AngularVelocity = ReadVec(o["angular"]),
            CurrentStage = (int?)o["current_stage"] ?? -1,
            Throttle = (double?)o["throttle"] ?? 0.0,
            RcsOn = (bool?)o["rcs"] ?? false,
            GearDown = (bool?)o["gear"] ?? true,
            LightsOn = (bool?)o["lights"] ?? true,
        };

        var entries = o["parts"]?.AsArray() ?? [];
        var docked = new List<(DockingPortModule Port, int Other)>();
        foreach (var node in entries)
        {
            if (node is not JsonObject e)
                return null;
            var id = (string?)e["part"] ?? "";
            Part part;
            if (id.EndsWith("#coque", StringComparison.Ordinal) && catalog.Template(id[..^6]) is { } fairingBase
                && e["modules"]?["fairing"] is JsonObject shell && shell["profile"] is JsonArray points)
            {
                var profile = points.OfType<JsonArray>().Select(a => ((double)a[0]!, (double)a[1]!)).ToList();
                part = Vessel.MakeFairingShell(fairingBase, profile, (double?)shell["mass"] ?? 0.0, (int?)shell["half"] ?? 1);
            }
            else if (catalog.Template(id) is { } template)
                part = template.Clone();
            else
                return null;

            part.Position = ReadVec(e["pos"]);
            part.Rotation = ReadQuat(e["rot"]);
            part.Stage = (int?)e["stage"] ?? -1;
            part.Temperature = (double?)e["temp"] ?? 290.0;
            part.OriginOwner = (string?)e["origin"];
            part.Crew = (int?)e["crew"] ?? part.CrewCapacity;
            if (e["tweaks"] is JsonObject tweaks)
                foreach (var (key, value) in tweaks)
                    if (value is not null)
                        Tweaks.Set(part, key, (double)value);
            var modules = e["modules"] as JsonObject;
            foreach (var m in part.Modules)
            {
                switch (m)
                {
                    case TankModule t:
                        t.Amount = (double?)modules?["tank"] ?? t.Amount;
                        break;
                    case RcsModule r:
                        r.Amount = (double?)modules?["rcs"] ?? r.Amount;
                        break;
                    case EngineModule en:
                        en.Active = (bool?)modules?["engine"] ?? en.Active;
                        en.Burned = (double?)modules?["burned"] ?? en.Burned;
                        en.Cutoff = en.BurnTime > 0.0 && en.Burned >= en.BurnTime;
                        break;
                    case DecouplerModule d:
                        d.Fired = (bool?)modules?["decoupler"] ?? d.Fired;
                        break;
                    case ParachuteModule c:
                        if (modules?["parachute"] is JsonObject pc)
                        {
                            c.State = (ParachuteState)((int?)pc["state"] ?? 0);
                            c.Opening = (double?)pc["opening"] ?? 0.0;
                        }
                        break;
                    case HeatshieldModule h:
                        h.Ablator = (double?)modules?["heatshield"] ?? h.Ablator;
                        break;
                    case WheelModule w:
                        w.Extension = (double?)modules?["wheel"] ?? w.Extension;
                        break;
                    case StorageModule st:
                        if (modules?["storage"] is JsonObject contents)
                            st.Contents = contents.Where(kv => kv.Value is not null).ToDictionary(kv => kv.Key, kv => (double)kv.Value!);
                        break;
                    case DrillModule dr:
                        if (modules?["drill"] is JsonObject drill)
                        {
                            dr.On = (bool?)drill["on"] ?? true;
                            dr.Dug = (double?)drill["dug"] ?? 0.0;
                            dr.HoleRadius = (double?)drill["hole"] ?? 0.0;
                            dr.Extracted = (double?)drill["extracted"] ?? 0.0;
                            dr.Wear = (double?)drill["wear"] ?? 0.0;
                            dr.Broken = (bool?)drill["broken"] ?? false;
                        }
                        break;
                    case TrainModule tr:
                        tr.Wear = (double?)modules?["train_wear"] ?? 0.0;
                        tr.Broken = (bool?)modules?["train_broken"] ?? false;
                        tr.RescueUt = (double?)modules?["train_rescue"] ?? double.NaN;
                        break;
                    case ConverterModule cv:
                        cv.On = (bool?)modules?["converter"] ?? true;
                        cv.Wear = (double?)modules?["converter_wear"] ?? 0.0;
                        cv.Broken = (bool?)modules?["converter_broken"] ?? false;
                        break;
                    case BatteryModule bt:
                        bt.Stored = (double?)modules?["battery"] ?? bt.Stored;
                        break;
                    case SuitModule su:
                        su.Oxygen = (double?)modules?["oxygen"] ?? su.Oxygen;
                        break;
                    case LifeSupportModule ls:
                        if (modules?["life"] is JsonArray { Count: 4 } life)
                            (ls.Oxygen, ls.Water, ls.Food, ls.Co2) = ((double)life[0]!, (double)life[1]!, (double)life[2]!, (double)life[3]!);
                        break;
                    case ColonyCoreModule cc:
                        if (modules?["colony"] is JsonObject colony)
                        {
                            cc.Founded = (bool?)colony["founded"] ?? false;
                            cc.ColonyName = (string?)colony["name"] ?? "";
                            cc.FoundedUt = (double?)colony["ut"] ?? 0.0;
                        }
                        break;
                    case FairingModule f when f.Half == 0:
                        f.Deployed = (bool?)modules?["fairing"]?["deployed"] ?? false;
                        break;
                    case DockingPortModule dp:
                        if ((int?)modules?["docked"] is { } other)
                            docked.Add((dp, other));
                        break;
                }
            }
            v.Parts.Add(part);
        }

        // Arbre et amarrages, une fois toutes les pièces créées.
        for (var i = 0; i < entries.Count; i++)
        {
            var parent = (int?)entries[i]?["parent"] ?? -1;
            if (parent < 0 || parent >= v.Parts.Count)
                continue;
            v.Parts[i].Parent = v.Parts[parent];
            v.Parts[i].ParentIndex = parent;
            v.Parts[parent].Children.Add(v.Parts[i]);
        }
        foreach (var (port, other) in docked)
            if (other >= 0 && other < v.Parts.Count)
                port.DockedTo = v.Parts[other];

        v.Rebuild();
        if ((bool?)o["sas"] == true)
        {
            v.SetSas(Enum.TryParse<SasMode>((string?)o["sas_mode"], out var mode) ? mode : SasMode.Stability);
        }
        v.RestoreGroundState((bool?)o["landed"] ?? false, (bool?)o["crashed"] ?? false);
        v.Samples.AddRange((o["samples"]?.AsArray() ?? []).Select(n => (string?)n).OfType<string>());
        v.ScienceData.AddRange((o["science"]?.AsArray() ?? []).Select(n => (string?)n).OfType<string>());
        return v;
    }

    public static JsonArray Vec(DVec3 v) => [v.X, v.Y, v.Z];

    internal static JsonArray Quat(DQuat q) => [q.W, q.X, q.Y, q.Z];

    public static DVec3 ReadVec(JsonNode? n) =>
        n is JsonArray a && a.Count >= 3 ? new DVec3((double)a[0]!, (double)a[1]!, (double)a[2]!) : DVec3.Zero;

    internal static DQuat ReadQuat(JsonNode? n) =>
        n is JsonArray a && a.Count >= 4
            ? new DQuat((double)a[0]!, (double)a[1]!, (double)a[2]!, (double)a[3]!).Normalized()
            : DQuat.Identity;
}
