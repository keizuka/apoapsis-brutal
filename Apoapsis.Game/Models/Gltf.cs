using System.Buffers.Binary;
using System.Text.Json.Nodes;
using Apoapsis.Core;
using Apoapsis.Render;
using Brutal.StbApi;

namespace Apoapsis.Game.Models;

/// <summary>Modèle glTF importé : maillage (repère du fichier, en mètres) et images de ses textures.</summary>
public sealed class ImportedModel
{
    public required PartModel Mesh { get; init; }

    /// <summary>Images des textures (index local, réécrit en couche globale par <see cref="ModelLibrary"/>).</summary>
    public required List<PlanetImage> Images { get; init; }

    /// <summary>Boîte englobante (repère du fichier, mètres).</summary>
    public DVec3 Min, Max;

    /// <summary>Nœuds nommés du fichier (repère du fichier, après transformations) :
    /// les pièces d'un poste modélisé s'y accrochent par leur nom.</summary>
    public Dictionary<string, ModelNode> Nodes { get; } = [];

    /// <summary>Sommets d'un nœud nommé et de tous ses descendants (plage contiguë, parcours en profondeur).</summary>
    public Dictionary<string, (int First, int Count)> Subtrees { get; } = [];

    /// <summary>Squelette et influences des sommets (modèle articulé), null pour un maillage figé.</summary>
    public SkinRig? Skin { get; set; }
}

/// <summary>
/// Nœud nommé d'un fichier glTF : position, axes unitaires (x, y, z locaux du nœud
/// dans le repère du fichier) et boîte englobante de son maillage.
/// </summary>
public sealed record ModelNode(string Name, DVec3 Position, DVec3 AxisX, DVec3 AxisY, DVec3 AxisZ, DVec3 Min, DVec3 Max,
    int FirstVertex = 0, int VertexCount = 0)
{
    public DVec3 Size => Max - Min;

    /// <summary>Taille du nœud selon ses propres axes (avant rotation), ou zéro sans maillage.</summary>
    public DVec3 LocalSize => new(
        AxisX.Dot(Size), AxisY.Dot(Size), AxisZ.Dot(Size));
}

/// <summary>
/// Lecteur glTF 2.0 binaire (.glb) : hiérarchie de nœuds (matrice ou TRS), primitives
/// triangulaires (positions, normales, coordonnées de texture, indices 8/16/32 bits),
/// matériaux (couleur de base et texture de couleur, images JPEG/PNG embarquées ; la
/// variante WebP d'EXT_texture_webp est ignorée au profit de la source de repli ; fini
/// du jeu lu dans extras.finish, mat par défaut).
/// </summary>
public static class Gltf
{
    public static ImportedModel Load(string path, double unitScale = 1.0) => Parse(File.ReadAllBytes(path), unitScale);

    public static ImportedModel Parse(byte[] glb, double unitScale = 1.0)
    {
        if (glb.Length < 20 || BinaryPrimitives.ReadUInt32LittleEndian(glb) != 0x46546C67)
            throw new InvalidDataException("pas un fichier GLB");

        JsonObject? json = null;
        var bin = ReadOnlyMemory<byte>.Empty;
        for (var off = 12; off + 8 <= glb.Length;)
        {
            var length = (int)BinaryPrimitives.ReadUInt32LittleEndian(glb.AsSpan(off));
            var type = BinaryPrimitives.ReadUInt32LittleEndian(glb.AsSpan(off + 4));
            var chunk = new ReadOnlyMemory<byte>(glb, off + 8, length);
            if (type == 0x4E4F534A)
                json = JsonNode.Parse(chunk.Span) as JsonObject;
            else if (type == 0x004E4942)
                bin = chunk;
            off += 8 + ((length + 3) & ~3);
        }
        if (json is null)
            throw new InvalidDataException("GLB sans JSON");

        var reader = new Reader(json, bin);
        var images = new List<PlanetImage>();
        var imageOfTexture = new Dictionary<int, int>();
        var model = new PartModel();
        var result = new ImportedModel { Mesh = model, Images = images };
        var rig = ParseSkin(json);
        var skinJoints = new List<int>();
        var skinWeights = new List<float>();
        var min = new DVec3(double.MaxValue, double.MaxValue, double.MaxValue);
        var max = -min;

        // Texture → image locale (décodée une fois).
        int TextureLayer(int textureIndex)
        {
            if (imageOfTexture.TryGetValue(textureIndex, out var cached))
                return cached;
            var layer = -1;
            if (json["textures"]?[textureIndex] is JsonObject tex)
            {
                // Source de repli (JPEG/PNG), sinon la WebP d'EXT_texture_webp dont on cherche
                // la jumelle JPEG/PNG du même nom (gltf-transform supprime le lien de repli).
                var source = (int?)tex["source"] ?? (int?)tex["extensions"]?["EXT_texture_webp"]?["source"];
                if (source is { } s && json["images"]?[s] is JsonObject img && (string?)img["mimeType"] == "image/webp")
                {
                    var name = (string?)img["name"];
                    var twin = json["images"]!.AsArray().Select((x, i) => (x, i))
                        .FirstOrDefault(t => t.i != s && (string?)t.x?["name"] == name && (string?)t.x?["mimeType"] != "image/webp");
                    source = twin.x is not null ? twin.i : null;
                }
                if (source is { } chosen && reader.Image(chosen) is { } image)
                {
                    images.Add(image);
                    layer = images.Count - 1;
                }
            }
            imageOfTexture[textureIndex] = layer;
            return layer;
        }

        var sceneIndex = (int?)json["scene"] ?? 0;
        var roots = json["scenes"]?[sceneIndex]?["nodes"]?.AsArray().Select(n => (int)n!).ToList()
                    ?? Enumerable.Range(0, json["nodes"]?.AsArray().Count ?? 0).ToList();

        void Visit(int index, Matrix parent)
        {
            if (json["nodes"]?[index] is not JsonObject node)
                return;
            var world = parent * Matrix.Of(node);
            var skinned = rig is not null && (int?)node["skin"] is not null;
            var nodeFirst = model.Positions.Count;
            var nodeMin = new DVec3(double.MaxValue, double.MaxValue, double.MaxValue);
            var nodeMax = -nodeMin;
            var hasNodeBox = false;
            if ((int?)node["mesh"] is { } meshIndex && json["meshes"]?[meshIndex] is JsonObject mesh)
            {
                foreach (var prim in (mesh["primitives"]?.AsArray() ?? []).OfType<JsonObject>())
                {
                    if (((int?)prim["mode"] ?? 4) != 4 || prim["attributes"] is not JsonObject attrs || (int?)attrs["POSITION"] is not { } posAcc)
                        continue;
                    var positions = reader.Floats(posAcc, 3);
                    var normals = (int?)attrs["NORMAL"] is { } nAcc ? reader.Floats(nAcc, 3) : null;
                    var uvs = (int?)attrs["TEXCOORD_0"] is { } tAcc ? reader.Floats(tAcc, 2) : null;
                    var indices = (int?)prim["indices"] is { } iAcc ? reader.Indices(iAcc) : Enumerable.Range(0, positions.Length / 3).ToArray();

                    // Matériau : couleur de base et texture.
                    var color = (r: 1.0, g: 1.0, b: 1.0); // valeur par défaut de glTF
                    var layer = -1;
                    var finish = Finish.Matte;
                    if ((int?)prim["material"] is { } matIndex && json["materials"]?[matIndex] is JsonObject material)
                    {
                        var pbr = material["pbrMetallicRoughness"] as JsonObject;
                        if (pbr?["baseColorFactor"] is JsonArray f && f.Count >= 3)
                            color = ((double)f[0]!, (double)f[1]!, (double)f[2]!);
                        if ((int?)pbr?["baseColorTexture"]?["index"] is { } texIndex && uvs is not null)
                            layer = TextureLayer(texIndex);
                        // Fini propre au jeu (extras.finish), posé par nos générateurs de modèles.
                        finish = (string?)material["extras"]?["finish"] switch
                        {
                            "paint" => Finish.Paint,
                            "metal" => Finish.Metal,
                            "glass" => Finish.Glass,
                            "emissive" => Finish.Emissive,
                            // Découpe alpha (cheveux, feuillages) : les texels transparents sont écartés.
                            _ => (string?)material["alphaMode"] == "MASK" ? Finish.Cutout : Finish.Matte,
                        };
                    }
                    var rgba = PartModel.Color(color.r, color.g, color.b, finish);

                    // Peau : les sommets sont déjà dans l'espace de liaison du squelette ;
                    // la transformation du nœud ne s'applique pas (spécification glTF).
                    var meshWorld = skinned ? Matrix.Identity : world;
                    var normalMatrix = meshWorld.Normal();
                    var first = model.Positions.Count;
                    var vertexCount = positions.Length / 3;
                    if (skinned)
                    {
                        var jointData = (int?)attrs["JOINTS_0"] is { } ja ? reader.Ints(ja, 4) : null;
                        var weightData = (int?)attrs["WEIGHTS_0"] is { } wa ? reader.Floats(wa, 4) : null;
                        for (var i = 0; i < vertexCount; i++)
                            for (var c = 0; c < 4; c++)
                            {
                                skinJoints.Add(jointData is null ? 0 : jointData[i * 4 + c]);
                                skinWeights.Add(weightData is null ? (c == 0 ? 1f : 0f) : weightData[i * 4 + c]);
                            }
                    }
                    for (var i = 0; i < vertexCount; i++)
                    {
                        var p = meshWorld.Transform(new DVec3(positions[i * 3], positions[i * 3 + 1], positions[i * 3 + 2])) * unitScale;
                        var n = normals is null ? DVec3.UnitY : normalMatrix.TransformVector(new DVec3(normals[i * 3], normals[i * 3 + 1], normals[i * 3 + 2]));
                        n = n.LengthSquared() > 1e-12 ? n.Normalized() : DVec3.UnitY;
                        var u = uvs is null ? 0f : uvs[i * 2];
                        var v = uvs is null ? 0f : uvs[i * 2 + 1];
                        model.AddVertex(p, n, rgba, u, v, layer);
                        min = new DVec3(Math.Min(min.X, p.X), Math.Min(min.Y, p.Y), Math.Min(min.Z, p.Z));
                        max = new DVec3(Math.Max(max.X, p.X), Math.Max(max.Y, p.Y), Math.Max(max.Z, p.Z));
                        nodeMin = new DVec3(Math.Min(nodeMin.X, p.X), Math.Min(nodeMin.Y, p.Y), Math.Min(nodeMin.Z, p.Z));
                        nodeMax = new DVec3(Math.Max(nodeMax.X, p.X), Math.Max(nodeMax.Y, p.Y), Math.Max(nodeMax.Z, p.Z));
                        hasNodeBox = true;
                    }
                    var flip = meshWorld.Determinant() < 0.0;
                    for (var i = 0; i + 2 < indices.Length; i += 3)
                    {
                        if (flip)
                            model.AddTriangle(first + indices[i], first + indices[i + 2], first + indices[i + 1]);
                        else
                            model.AddTriangle(first + indices[i], first + indices[i + 1], first + indices[i + 2]);
                    }
                }
            }
            // Nœud nommé : on garde sa position et ses axes pour y accrocher des instruments.
            if ((string?)node["name"] is { Length: > 0 } nodeName && !result.Nodes.ContainsKey(nodeName))
            {
                static DVec3 Unit(DVec3 v) => v.LengthSquared() > 1e-18 ? v.Normalized() : DVec3.Zero;
                result.Nodes[nodeName] = new ModelNode(nodeName,
                    world.Transform(DVec3.Zero),
                    Unit(world.TransformVector(DVec3.UnitX)),
                    Unit(world.TransformVector(DVec3.UnitY)),
                    Unit(world.TransformVector(DVec3.UnitZ)),
                    hasNodeBox ? nodeMin : DVec3.Zero,
                    hasNodeBox ? nodeMax : DVec3.Zero,
                    nodeFirst, model.Positions.Count - nodeFirst);
            }
            foreach (var child in (node["children"]?.AsArray() ?? []).Select(c => (int)c!))
                Visit(child, world);
            if ((string?)node["name"] is { Length: > 0 } subtreeName && !result.Subtrees.ContainsKey(subtreeName))
                result.Subtrees[subtreeName] = (nodeFirst, model.Positions.Count - nodeFirst);
        }

        foreach (var root in roots)
            Visit(root, Matrix.Identity);
        if (rig is not null)
        {
            rig.VertexJoints = [.. skinJoints];
            rig.VertexWeights = [.. skinWeights];
            if (rig.VertexJoints.Length == model.Positions.Count * 4)
                result.Skin = rig;
            else
                Console.WriteLine($"[apoapsis] peau ignorée : {rig.VertexJoints.Length / 4} sommets influencés " +
                                  $"pour {model.Positions.Count} sommets");
        }
        result.Min = min;
        result.Max = max;
        return result;
    }

    /// <summary>Squelette du fichier (peau n° 0) : noms, parents, matrices locales et monde au repos.</summary>
    private static SkinRig? ParseSkin(JsonObject json)
    {
        if (json["skins"]?[0] is not JsonObject skin || skin["joints"] is not JsonArray joints
            || json["nodes"] is not JsonArray nodes || joints.Count == 0)
            return null;
        var count = joints.Count;
        var names = new string[count];
        var parent = new int[count];
        var local = new double[count][];
        var rest = new double[count][];
        var jointOfNode = new Dictionary<int, int>();
        for (var k = 0; k < count; k++)
            jointOfNode[(int)joints[k]!] = k;
        var nodeParent = new Dictionary<int, int>();
        for (var n = 0; n < nodes.Count; n++)
            if (nodes[n]?["children"] is JsonArray children)
                foreach (var child in children)
                    nodeParent[(int)child!] = n;
        for (var k = 0; k < count; k++)
        {
            var nodeIndex = (int)joints[k]!;
            var node = (JsonObject)nodes[nodeIndex]!;
            names[k] = (string?)node["name"] ?? $"articulation{k}";
            local[k] = Matrix.Of(node).ToArray();
            parent[k] = nodeParent.TryGetValue(nodeIndex, out var p) && jointOfNode.TryGetValue(p, out var pk) ? pk : -1;
        }

        // Monde de tous les nœuds (les articulations peuvent être accrochées sous des
        // nœuds ordinaires : la racine du fichier porte l'échelle et l'orientation).
        var world = new double[nodes.Count][];
        double[] NodeWorld(int n)
        {
            if (world[n] is { } cached)
                return cached;
            var localNode = Matrix.Of((JsonObject)nodes[n]!).ToArray();
            world[n] = nodeParent.TryGetValue(n, out var p) ? Multiply(NodeWorld(p), localNode) : localNode;
            return world[n];
        }

        var prefix = new double[count][];
        for (var k = 0; k < count; k++)
        {
            var nodeIndex = (int)joints[k]!;
            rest[k] = NodeWorld(nodeIndex);
            prefix[k] = parent[k] < 0 && nodeParent.TryGetValue(nodeIndex, out var pn)
                ? NodeWorld(pn)
                : Matrix.Identity.ToArray();
        }
        return new SkinRig
        {
            Names = names, Parent = parent, Local = local, RestWorld = rest, RootPrefix = prefix,
        };
    }

    /// <summary>Produit de deux matrices 4 × 4 en colonnes (tableaux de 16 doubles).</summary>
    private static double[] Multiply(double[] a, double[] b)
    {
        var m = new double[16];
        for (var col = 0; col < 4; col++)
            for (var row = 0; row < 4; row++)
            {
                var sum = 0.0;
                for (var k = 0; k < 4; k++)
                    sum += a[k * 4 + row] * b[col * 4 + k];
                m[col * 4 + row] = sum;
            }
        return m;
    }

    /// <summary>Accès aux tampons, accesseurs et images du fichier.</summary>
    private sealed class Reader(JsonObject json, ReadOnlyMemory<byte> bin)
    {
        private ReadOnlySpan<byte> View(int index, out int stride)
        {
            var view = json["bufferViews"]![index]!;
            var offset = (int?)view["byteOffset"] ?? 0;
            var length = (int)view["byteLength"]!;
            stride = (int?)view["byteStride"] ?? 0;
            return bin.Span.Slice(offset, length);
        }

        public float[] Floats(int accessor, int components)
        {
            var a = json["accessors"]![accessor]!;
            var count = (int)a["count"]!;
            var result = new float[count * components];
            if ((int?)a["bufferView"] is not { } viewIndex)
                return result;
            var span = View(viewIndex, out var stride);
            var start = (int?)a["byteOffset"] ?? 0;
            var type = (int)a["componentType"]!;
            var size = type == 5126 ? 4 : type is 5123 or 5122 ? 2 : 1;
            if (stride == 0)
                stride = size * components;
            for (var i = 0; i < count; i++)
                for (var c = 0; c < components; c++)
                {
                    var at = start + i * stride + c * size;
                    result[i * components + c] = type switch
                    {
                        5126 => BinaryPrimitives.ReadSingleLittleEndian(span[at..]),
                        5123 => BinaryPrimitives.ReadUInt16LittleEndian(span[at..]) / 65535f,
                        5122 => BinaryPrimitives.ReadInt16LittleEndian(span[at..]) / 32767f,
                        5121 => span[at] / 255f,
                        _ => (sbyte)span[at] / 127f,
                    };
                }
            return result;
        }

        /// <summary>Entiers bruts d'un accesseur (indices d'articulation, non normalisés).</summary>
        public int[] Ints(int accessor, int components)
        {
            var a = json["accessors"]![accessor]!;
            var count = (int)a["count"]!;
            var result = new int[count * components];
            if ((int?)a["bufferView"] is not { } viewIndex)
                return result;
            var span = View(viewIndex, out var stride);
            var start = (int?)a["byteOffset"] ?? 0;
            var type = (int)a["componentType"]!;
            var size = type switch { 5126 => 4, 5125 => 4, 5123 or 5122 => 2, _ => 1 };
            if (stride == 0)
                stride = size * components;
            for (var i = 0; i < count; i++)
                for (var c = 0; c < components; c++)
                {
                    var at = start + i * stride + c * size;
                    result[i * components + c] = type switch
                    {
                        5125 => (int)BinaryPrimitives.ReadUInt32LittleEndian(span[at..]),
                        5126 => (int)BinaryPrimitives.ReadSingleLittleEndian(span[at..]),
                        5123 => BinaryPrimitives.ReadUInt16LittleEndian(span[at..]),
                        5122 => BinaryPrimitives.ReadInt16LittleEndian(span[at..]),
                        5121 => span[at],
                        _ => (sbyte)span[at],
                    };
                }
            return result;
        }

        public int[] Indices(int accessor)
        {
            var a = json["accessors"]![accessor]!;
            var count = (int)a["count"]!;
            var span = View((int)a["bufferView"]!, out _);
            var start = (int?)a["byteOffset"] ?? 0;
            var type = (int)a["componentType"]!;
            var result = new int[count];
            for (var i = 0; i < count; i++)
                result[i] = type switch
                {
                    5125 => (int)BinaryPrimitives.ReadUInt32LittleEndian(span[(start + i * 4)..]),
                    5123 => BinaryPrimitives.ReadUInt16LittleEndian(span[(start + i * 2)..]),
                    _ => span[start + i],
                };
            return result;
        }

        /// <summary>Image JPEG/PNG embarquée, décodée en RGBA (null si illisible ou WebP seul).</summary>
        public PlanetImage? Image(int index)
        {
            if (json["images"]?[index] is not JsonObject image || (int?)image["bufferView"] is not { } viewIndex)
                return null;
            if ((string?)image["mimeType"] == "image/webp")
                return null;
            var bytes = View(viewIndex, out _).ToArray();
            using var decoded = Stb.LoadFromMemory(bytes, 4);
            if (decoded.IsNull())
                return null;
            return new PlanetImage { Width = decoded.Width, Height = decoded.Height, Rgba = decoded.AsSpan().ToArray() };
        }
    }

    /// <summary>Matrice 4 × 4 en colonnes (convention glTF).</summary>
    private readonly struct Matrix
    {
        private readonly double[] _m; // m[col * 4 + row]

        private Matrix(double[] m) => _m = m;

        public static readonly Matrix Identity = new([1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1]);

        public static Matrix Of(JsonObject node)
        {
            if (node["matrix"] is JsonArray m && m.Count == 16)
                return new Matrix([.. m.Select(x => (double)x!)]);
            var t = node["translation"] is JsonArray ta ? new DVec3((double)ta[0]!, (double)ta[1]!, (double)ta[2]!) : DVec3.Zero;
            var r = node["rotation"] is JsonArray ra
                ? new DQuat((double)ra[3]!, (double)ra[0]!, (double)ra[1]!, (double)ra[2]!).Normalized()
                : DQuat.Identity;
            var s = node["scale"] is JsonArray sa ? new DVec3((double)sa[0]!, (double)sa[1]!, (double)sa[2]!) : new DVec3(1, 1, 1);
            var x = r.Rotate(DVec3.UnitX) * s.X;
            var y = r.Rotate(DVec3.UnitY) * s.Y;
            var z = r.Rotate(DVec3.UnitZ) * s.Z;
            return new Matrix([x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, t.X, t.Y, t.Z, 1]);
        }

        public static Matrix operator *(Matrix a, Matrix b)
        {
            var m = new double[16];
            for (var col = 0; col < 4; col++)
                for (var row = 0; row < 4; row++)
                {
                    var sum = 0.0;
                    for (var k = 0; k < 4; k++)
                        sum += a._m[k * 4 + row] * b._m[col * 4 + k];
                    m[col * 4 + row] = sum;
                }
            return new Matrix(m);
        }

        public DVec3 Transform(DVec3 p) => new(
            _m[0] * p.X + _m[4] * p.Y + _m[8] * p.Z + _m[12],
            _m[1] * p.X + _m[5] * p.Y + _m[9] * p.Z + _m[13],
            _m[2] * p.X + _m[6] * p.Y + _m[10] * p.Z + _m[14]);

        public DVec3 TransformVector(DVec3 v) => new(
            _m[0] * v.X + _m[4] * v.Y + _m[8] * v.Z,
            _m[1] * v.X + _m[5] * v.Y + _m[9] * v.Z,
            _m[2] * v.X + _m[6] * v.Y + _m[10] * v.Z);

        public double[] ToArray() => (double[])_m.Clone();

        public double Determinant() =>
            _m[0] * (_m[5] * _m[10] - _m[9] * _m[6]) - _m[4] * (_m[1] * _m[10] - _m[9] * _m[2]) + _m[8] * (_m[1] * _m[6] - _m[5] * _m[2]);

        /// <summary>Matrice des normales : transposée de l'inverse de la partie 3 × 3.</summary>
        public Matrix Normal()
        {
            double a = _m[0], b = _m[4], c = _m[8], d = _m[1], e = _m[5], f = _m[9], g = _m[2], h = _m[6], i = _m[10];
            var det = Determinant();
            if (Math.Abs(det) < 1e-18)
                return Identity;
            var inv = 1.0 / det;
            // (M⁻¹)ᵀ = cofacteurs / det ; rangement en colonnes.
            double c00 = e * i - f * h, c01 = f * g - d * i, c02 = d * h - e * g;
            double c10 = c * h - b * i, c11 = a * i - c * g, c12 = b * g - a * h;
            double c20 = b * f - c * e, c21 = c * d - a * f, c22 = a * e - b * d;
            return new Matrix([
                c00 * inv, c10 * inv, c20 * inv, 0,
                c01 * inv, c11 * inv, c21 * inv, 0,
                c02 * inv, c12 * inv, c22 * inv, 0,
                0, 0, 0, 1]);
        }
    }
}
