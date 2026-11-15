using Apoapsis.Core;

namespace Apoapsis.Game;

/// <summary>
/// Objets montrés dans la scène autour des astronautes et des colonies : caisse de pièces portée à
/// la main, impacts de micrométéorites sur les machines touchées (jusqu'à leur réparation).
/// </summary>
public sealed partial class Game
{
    /// <summary>Impacts de micrométéorites : vaisseau, indice de la pièce touchée.</summary>
    public HashSet<(string Vessel, int Part)> Impacts { get; } = [];

    private void AppendProps(Apoapsis.Render.SceneView scene, DVec3 camPos, double ut)
    {
        // Caisse portée à la main droite par les astronautes.
        foreach (var v in Others.Append(Vessel))
        {
            if (v.Parts is not [{ Id: "astronaute" }] || CarriedSpares.GetValueOrDefault(v.Id) <= 0.0)
                continue;
            var abs = v == Vessel ? VesselPosition() : System.AbsolutePosition(v.RefBody, ut) + v.Position;
            var right = -v.Attitude.Rotate(DVec3.UnitX);
            var up = v.Attitude.Rotate(DVec3.UnitY);
            VesselMesh.AddModel(scene, PartModel.SparesCrate(), abs + right * 0.32 - up * 0.15 - camPos, v.Attitude);
        }
        // Impacts : cratère noirci et éclats sur la machine, tant qu'elle n'est pas réparée.
        foreach (var (id, index) in Impacts.ToList())
        {
            if (VesselById(id) is not { } v || index >= v.Parts.Count)
            {
                Impacts.Remove((id, index));
                continue;
            }
            var part = v.Parts[index];
            if (part.Module<DrillModule>() is not { Broken: true } && part.Module<ConverterModule>() is not { Broken: true })
            {
                Impacts.Remove((id, index));
                continue;
            }
            if (v.RefBody != Vessel.RefBody)
                continue;
            var abs = (v == Vessel ? VesselPosition() : System.AbsolutePosition(v.RefBody, ut) + v.Position)
                      + v.Attitude.Rotate(part.Position - v.CenterOfMassLocal);
            if ((abs - camPos).Length() > 2000.0)
                continue;
            var up = v.Position.Normalized();
            var top = abs + up * (Math.Max(part.Height, part.SizeY) * 0.5 + 0.02);
            VesselMesh.AddModel(scene, PartModel.ImpactMark(), top - camPos, DQuat.FromTo(DVec3.UnitY, up).Normalized());
        }
    }
}
