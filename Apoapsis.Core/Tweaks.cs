namespace Apoapsis.Core;

/// <summary>Un réglage d'une pièce (menu du clic droit) : curseur ou case à cocher.</summary>
public sealed record Tweak(string Key, string Label, double Min, double Max, bool Toggle = false, string Unit = "", double Default = 0.0);

/// <summary>
/// Réglages des pièces, comme le menu du clic droit de KSP : limiteur de poussée et de
/// cardan, débattement, angle de déploiement (volets), inversion et axes des gouvernes,
/// roues (moteur, direction, freins), RCS, verrouillage des réservoirs, parachutes,
/// antennes, machines. Les valeurs différentes du défaut s'enregistrent dans le plan.
/// </summary>
public static class Tweaks
{
    public static IEnumerable<Tweak> For(Part p)
    {
        foreach (var m in p.Modules)
            switch (m)
            {
                case EngineModule e:
                    yield return new Tweak("engine.limit", "Limiteur de poussée", 0, 100, Unit: "%", Default: 100);
                    if (e.Gimbal > 0.0)
                        yield return new Tweak("engine.gimbal", "Débattement du cardan", 0, 100, Unit: "%", Default: 100);
                    if (!e.Solid)
                        yield return new Tweak("engine.on", "Moteur allumé", 0, 1, Toggle: true, Default: 0);
                    break;
                case AeroSurfaceModule { IsControl: true } s:
                    yield return new Tweak("ctrl.authority", "Débattement", 0, 100, Unit: "%", Default: 100);
                    yield return new Tweak("ctrl.deploy", "Angle de déploiement", -40, 40, Unit: "°", Default: 0);
                    yield return new Tweak("ctrl.deployed", "Déployée (volet)", 0, 1, Toggle: true);
                    yield return new Tweak("ctrl.invert", "Inverser", 0, 1, Toggle: true);
                    yield return new Tweak("ctrl.pitch", "Tangage", 0, 1, Toggle: true, Default: 1);
                    yield return new Tweak("ctrl.yaw", "Lacet", 0, 1, Toggle: true, Default: 1);
                    yield return new Tweak("ctrl.roll", "Roulis", 0, 1, Toggle: true, Default: 1);
                    break;
                case WheelModule w:
                    yield return new Tweak("wheel.brake", "Force des freins", 0, 100, Unit: "%", Default: 100);
                    if (w.Motor > 0.0)
                        yield return new Tweak("wheel.motor", "Moteur de roue", 0, 1, Toggle: true, Default: 1);
                    if (w.Steer > 0.0)
                    {
                        yield return new Tweak("wheel.steer", "Roue directrice", 0, 1, Toggle: true, Default: 1);
                        yield return new Tweak("wheel.steerInvert", "Inverser la direction", 0, 1, Toggle: true);
                    }
                    break;
                case RcsModule:
                    yield return new Tweak("rcs.limit", "Limiteur RCS", 0, 100, Unit: "%", Default: 100);
                    break;
                case TankModule:
                    yield return new Tweak("tank.fill", "Remplissage", 0, 100, Unit: "%", Default: 100);
                    yield return new Tweak("tank.locked", "Réservoir verrouillé", 0, 1, Toggle: true);
                    break;
                case ParachuteModule:
                    yield return new Tweak("chute.altitude", "Altitude d'ouverture", 200, 5000, Unit: "m", Default: 1500);
                    yield return new Tweak("chute.pressure", "Pression mini", 1, 50, Unit: "kPa", Default: 4);
                    break;
                case DecouplerModule:
                    yield return new Tweak("decoupler.impulse", "Force d'éjection", 0, 200, Unit: "%", Default: 100);
                    break;
                case AntennaModule:
                    yield return new Tweak("antenna.on", "Antenne active", 0, 1, Toggle: true, Default: 1);
                    break;
                case DrillModule:
                    yield return new Tweak("drill.on", "Foreuse en marche", 0, 1, Toggle: true, Default: 1);
                    break;
                case ConverterModule:
                    yield return new Tweak("converter.on", "Machine en marche", 0, 1, Toggle: true, Default: 1);
                    break;
            }
    }

    public static double Get(Part p, string key)
    {
        double B(bool b) => b ? 1.0 : 0.0;
        return key switch
        {
            "engine.limit" => (p.Module<EngineModule>()?.ThrustLimit ?? 1.0) * 100.0,
            "engine.gimbal" => (p.Module<EngineModule>()?.GimbalLimit ?? 1.0) * 100.0,
            "engine.on" => B(p.Module<EngineModule>()?.Active ?? false),
            "ctrl.authority" => (p.Module<AeroSurfaceModule>()?.Authority ?? 1.0) * 100.0,
            "ctrl.deploy" => (p.Module<AeroSurfaceModule>()?.DeployAngle ?? 0.0) * 180.0 / Math.PI,
            "ctrl.deployed" => B(p.Module<AeroSurfaceModule>()?.Deployed ?? false),
            "ctrl.invert" => B(p.Module<AeroSurfaceModule>()?.Invert ?? false),
            "ctrl.pitch" => B(p.Module<AeroSurfaceModule>()?.PitchOn ?? true),
            "ctrl.yaw" => B(p.Module<AeroSurfaceModule>()?.YawOn ?? true),
            "ctrl.roll" => B(p.Module<AeroSurfaceModule>()?.RollOn ?? true),
            "wheel.brake" => (p.Module<WheelModule>()?.BrakeForce ?? 1.0) * 100.0,
            "wheel.motor" => B(p.Module<WheelModule>()?.MotorOn ?? true),
            "wheel.steer" => B(p.Module<WheelModule>()?.SteerOn ?? true),
            "wheel.steerInvert" => B(p.Module<WheelModule>()?.SteerInvert ?? false),
            "rcs.limit" => (p.Module<RcsModule>()?.ThrustLimit ?? 1.0) * 100.0,
            "tank.fill" => p.Module<TankModule>() is { Capacity: > 0.0 } t ? t.Amount / t.Capacity * 100.0 : 100.0,
            "tank.locked" => B(p.Module<TankModule>()?.Locked ?? false),
            "chute.altitude" => p.Module<ParachuteModule>()?.DeployAltitude ?? 1500.0,
            "chute.pressure" => (p.Module<ParachuteModule>()?.MinPressure ?? 0.04) * 101.325,
            "decoupler.impulse" => p.Module<DecouplerModule>() is { } d ? d.Impulse / Math.Max(d.BaseImpulse, 1e-9) * 100.0 : 100.0,
            "antenna.on" => B(p.Module<AntennaModule>()?.On ?? true),
            "drill.on" => B(p.Module<DrillModule>()?.On ?? true),
            "converter.on" => B(p.Module<ConverterModule>()?.On ?? true),
            _ => 0.0,
        };
    }

    public static void Set(Part p, string key, double value)
    {
        var on = value >= 0.5;
        switch (key)
        {
            case "engine.limit" when p.Module<EngineModule>() is { } e: e.ThrustLimit = Math.Clamp(value / 100.0, 0.0, 1.0); break;
            case "engine.gimbal" when p.Module<EngineModule>() is { } e: e.GimbalLimit = Math.Clamp(value / 100.0, 0.0, 1.0); break;
            case "engine.on" when p.Module<EngineModule>() is { } e: e.Active = on; break;
            case "ctrl.authority" when p.Module<AeroSurfaceModule>() is { } s: s.Authority = Math.Clamp(value / 100.0, 0.0, 1.0); break;
            case "ctrl.deploy" when p.Module<AeroSurfaceModule>() is { } s: s.DeployAngle = Math.Clamp(value, -40.0, 40.0) * Math.PI / 180.0; break;
            case "ctrl.deployed" when p.Module<AeroSurfaceModule>() is { } s: s.Deployed = on; break;
            case "ctrl.invert" when p.Module<AeroSurfaceModule>() is { } s: s.Invert = on; break;
            case "ctrl.pitch" when p.Module<AeroSurfaceModule>() is { } s: s.PitchOn = on; break;
            case "ctrl.yaw" when p.Module<AeroSurfaceModule>() is { } s: s.YawOn = on; break;
            case "ctrl.roll" when p.Module<AeroSurfaceModule>() is { } s: s.RollOn = on; break;
            case "wheel.brake" when p.Module<WheelModule>() is { } w: w.BrakeForce = Math.Clamp(value / 100.0, 0.0, 1.0); break;
            case "wheel.motor" when p.Module<WheelModule>() is { } w: w.MotorOn = on; break;
            case "wheel.steer" when p.Module<WheelModule>() is { } w: w.SteerOn = on; break;
            case "wheel.steerInvert" when p.Module<WheelModule>() is { } w: w.SteerInvert = on; break;
            case "rcs.limit" when p.Module<RcsModule>() is { } r: r.ThrustLimit = Math.Clamp(value / 100.0, 0.0, 1.0); break;
            case "tank.fill" when p.Module<TankModule>() is { } t: t.Amount = t.Capacity * Math.Clamp(value / 100.0, 0.0, 1.0); break;
            case "tank.locked" when p.Module<TankModule>() is { } t: t.Locked = on; break;
            case "chute.altitude" when p.Module<ParachuteModule>() is { } c: c.DeployAltitude = Math.Clamp(value, 50.0, 20000.0); break;
            case "chute.pressure" when p.Module<ParachuteModule>() is { } c: c.MinPressure = Math.Clamp(value / 101.325, 0.0, 1.0); break;
            case "decoupler.impulse" when p.Module<DecouplerModule>() is { } d: d.Impulse = d.BaseImpulse * Math.Clamp(value / 100.0, 0.0, 2.0); break;
            case "antenna.on" when p.Module<AntennaModule>() is { } a: a.On = on; break;
            case "drill.on" when p.Module<DrillModule>() is { } dr: dr.On = on; break;
            case "converter.on" when p.Module<ConverterModule>() is { } cv: cv.On = on; break;
        }
    }

    /// <summary>Réglages qui diffèrent du défaut (pour le plan). Le moteur allumé et le remplissage ont leurs propres champs.</summary>
    public static Dictionary<string, double> Snapshot(Part p)
    {
        var d = new Dictionary<string, double>();
        foreach (var t in For(p))
        {
            if (t.Key is "engine.on" or "tank.fill")
                continue;
            var v = Get(p, t.Key);
            if (Math.Abs(v - t.Default) > 1e-6)
                d[t.Key] = Math.Round(v, 4);
        }
        return d;
    }
}
