using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Brutal;
using Brutal.Pointers;
using Brutal.ShaderCApi;
using Brutal.StbApi;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;

namespace Apoapsis.Render;

/// <summary>
/// Maillage simple reconstruit chaque frame (vaisseau, débris) et capture d'écran
/// en PNG (<see cref="RequestCapture"/>), pour vérifier le rendu sans regarder l'écran.
/// </summary>
public unsafe sealed partial class Renderer
{
    private VkPipeline _meshPipeline;
    private VkPipeline _meshBlendPipeline; // fumée : mélange alpha, profondeur testée sans écriture
    private VkShaderModule _meshVsModule;
    private VkShaderModule _meshFsModule;
    private readonly VkBuffer[] _meshBuffers = new VkBuffer[FramesInFlight];
    private readonly VkDeviceMemory[] _meshMemory = new VkDeviceMemory[FramesInFlight];
    private readonly Ptr<MeshVertex>[] _meshMapped = new Ptr<MeshVertex>[FramesInFlight];
    private readonly VkBuffer[] _meshIndexBuffers = new VkBuffer[FramesInFlight];
    private readonly VkDeviceMemory[] _meshIndexMemory = new VkDeviceMemory[FramesInFlight];
    private readonly Ptr<uint>[] _meshIndexMapped = new Ptr<uint>[FramesInFlight];

    /// <summary>Maillages statiques chargés sur le GPU (gardés jusqu'à la fermeture).</summary>
    private readonly Dictionary<StaticMesh, (VkBuffer Vertices, VkDeviceMemory VertexMemory, VkBuffer Indices, VkDeviceMemory IndexMemory)> _statics = [];

    /// <summary>Dernière frame où chaque maillage statique a servi ; libéré après <see cref="StaticKeep"/> frames sans servir.</summary>
    private readonly Dictionary<StaticMesh, long> _staticUsed = [];
    private long _staticFrame;
    private const long StaticKeep = 600;

    /// <summary>Libère les maillages statiques oubliés (voie démontée, liaison arrachée…), bien après leur dernier usage.</summary>
    private void EvictStatics()
    {
        if (++_staticFrame % 120 != 0)
            return;
        foreach (var mesh in _staticUsed.Where(kv => _staticFrame - kv.Value > StaticKeep).Select(kv => kv.Key).ToList())
        {
            if (_statics.Remove(mesh, out var b))
            {
                _device.DestroyBuffer(b.Vertices, null);
                _device.FreeMemory(b.VertexMemory, null);
                _device.DestroyBuffer(b.Indices, null);
                _device.FreeMemory(b.IndexMemory, null);
            }
            _staticUsed.Remove(mesh);
        }
    }

    private string? _capturePath;

    /// <summary>Écrit la prochaine image rendue dans <paramref name="path"/> (PNG).</summary>
    public void RequestCapture(string path, int width = 0) => (_capturePath, _captureWidth) = (path, width);

    /// <summary>Largeur de la capture demandée (pixels, 0 : pleine taille) : vignette en 16:9, recadrée au centre puis réduite par moyenne de blocs.</summary>
    private int _captureWidth;

    /// <summary>Dernière capture terminée (null tant qu'aucune n'est écrite).</summary>
    public string? LastCapture { get; private set; }

    private void CreateMeshResources()
    {
        var baseDir = AppContext.BaseDirectory;
        var vs = ShaderCompiler.CompileToSpirV(Path.Combine(baseDir, "shaders", "mesh.vert"), ShaderKind.VertexShader);
        var fs = ShaderCompiler.CompileToSpirV(Path.Combine(baseDir, "shaders", "mesh.frag"), ShaderKind.FragmentShader);
        fixed (byte* pVs = vs)
        fixed (byte* pFs = fs)
        {
            var vsInfo = new VkShaderModuleCreateInfo { CodeSize = (ByteSize64)(ulong)vs.Length, Code = (int*)pVs };
            var fsInfo = new VkShaderModuleCreateInfo { CodeSize = (ByteSize64)(ulong)fs.Length, Code = (int*)pFs };
            _meshVsModule = _device.CreateShaderModule(in vsInfo, null);
            _meshFsModule = _device.CreateShaderModule(in fsInfo, null);
        }

        var vertexSize = (ByteSize)(SceneView.MaxMeshVertices * MeshVertex.Stride);
        var indexSize = (ByteSize)(SceneView.MaxMeshIndices * sizeof(uint));
        for (var i = 0; i < FramesInFlight; i++)
        {
            (_meshBuffers[i], _meshMemory[i]) = CreateCoherentBuffer(vertexSize, VkBufferUsageFlags.VertexBufferBit);
            _meshMapped[i] = _device.MapMemory<MeshVertex>(_meshMemory[i]);
            (_meshIndexBuffers[i], _meshIndexMemory[i]) = CreateCoherentBuffer(indexSize, VkBufferUsageFlags.IndexBufferBit);
            _meshIndexMapped[i] = _device.MapMemory<uint>(_meshIndexMemory[i]);
        }
    }

    private void DestroyMeshResources()
    {
        _device.DestroyShaderModule(_meshVsModule, null);
        _device.DestroyShaderModule(_meshFsModule, null);
        for (var i = 0; i < FramesInFlight; i++)
        {
            _device.DestroyBuffer(_meshBuffers[i], null);
            _device.FreeMemory(_meshMemory[i], null);
            _device.DestroyBuffer(_meshIndexBuffers[i], null);
            _device.FreeMemory(_meshIndexMemory[i], null);
        }
        foreach (var (vb, vm, ib, im) in _statics.Values)
        {
            _device.DestroyBuffer(vb, null);
            _device.FreeMemory(vm, null);
            _device.DestroyBuffer(ib, null);
            _device.FreeMemory(im, null);
        }
        _statics.Clear();
    }

    /// <summary>Tampons GPU d'un maillage statique, créés et remplis à sa première apparition.</summary>
    private (VkBuffer Vertices, VkDeviceMemory VertexMemory, VkBuffer Indices, VkDeviceMemory IndexMemory) StaticBuffers(StaticMesh mesh)
    {
        _staticUsed[mesh] = _staticFrame;
        if (_statics.TryGetValue(mesh, out var buffers))
            return buffers;
        var (vb, vm) = CreateCoherentBuffer((ByteSize)(Math.Max(mesh.Vertices.Length, 1) * MeshVertex.Stride), VkBufferUsageFlags.VertexBufferBit);
        mesh.Vertices.AsSpan().CopyTo(_device.MapMemory<MeshVertex>(vm).AsSpan(mesh.Vertices.Length));
        _device.UnmapMemory(vm);
        var (ib, im) = CreateCoherentBuffer((ByteSize)(Math.Max(mesh.Indices.Length, 1) * sizeof(uint)), VkBufferUsageFlags.IndexBufferBit);
        mesh.Indices.AsSpan().CopyTo(_device.MapMemory<uint>(im).AsSpan(mesh.Indices.Length));
        _device.UnmapMemory(im);
        return _statics[mesh] = (vb, vm, ib, im);
    }

    /// <summary>Dessine les maillages statiques de la frame (instance k+1 : transformation de l'emplacement StaticSlot + k).</summary>
    private void DrawStatics(CommandBuffer cb, SceneView scene, bool shadowPass = false)
    {
        var n = Math.Min(scene.StaticDraws.Count, SceneView.MaxStatics);
        for (var k = 0; k < n; k++)
        {
            var mesh = scene.StaticDraws[k].Mesh;
            // Passe principale : seulement ce qui est dans le champ ; passe d'ombre : tout ce qui projette.
            var draw = scene.StaticDraws[k];
            if (mesh.Indices.Length == 0 || (shadowPass ? !draw.Shadow : !draw.Visible) || !_statics.TryGetValue(mesh, out var b))
                continue;
            cb.BindVertexBuffers(0, [b.Vertices], [(ByteSize64)0]);
            cb.BindIndexBuffer(b.Indices, (ByteSize64)0, VkIndexType.UInt32);
            cb.DrawIndexed(mesh.Indices.Length, 1, 0, 0, k + 1);
        }
    }

    /// <summary>Pipeline du maillage simple : opaque, test et écriture de profondeur inversée.</summary>
    private void CreateMeshPipeline()
    {
        var main = "main\0"u8;
        var pMain = (byte*)Unsafe.AsPointer(ref MemoryMarshal.GetReference(main));

        VkPipelineShaderStageCreateInfo* stages = stackalloc VkPipelineShaderStageCreateInfo[2];
        stages[0] = new VkPipelineShaderStageCreateInfo { Stage = VkShaderStageFlags.VertexBit, Module = _meshVsModule, Name = pMain };
        stages[1] = new VkPipelineShaderStageCreateInfo { Stage = VkShaderStageFlags.FragmentBit, Module = _meshFsModule, Name = pMain };

        VkVertexInputBindingDescription binding = new()
        {
            Binding = 0,
            Stride = (ByteSize32)MeshVertex.Stride,
            InputRate = VkVertexInputRate.Vertex,
        };
        VkVertexInputAttributeDescription* attributes = stackalloc VkVertexInputAttributeDescription[6];
        attributes[0] = new VkVertexInputAttributeDescription { Location = 0, Binding = 0, Format = VkFormat.R32G32B32SFloat, Offset = (ByteSize32)0 };
        attributes[1] = new VkVertexInputAttributeDescription { Location = 1, Binding = 0, Format = VkFormat.R32G32B32SFloat, Offset = (ByteSize32)12 };
        attributes[2] = new VkVertexInputAttributeDescription { Location = 2, Binding = 0, Format = VkFormat.R8G8B8A8UNorm, Offset = (ByteSize32)24 };
        attributes[3] = new VkVertexInputAttributeDescription { Location = 3, Binding = 0, Format = VkFormat.R32G32B32SFloat, Offset = (ByteSize32)28 };
        attributes[4] = new VkVertexInputAttributeDescription { Location = 4, Binding = 0, Format = VkFormat.R32UInt, Offset = (ByteSize32)40 };
        attributes[5] = new VkVertexInputAttributeDescription { Location = 5, Binding = 0, Format = VkFormat.R32G32B32SFloat, Offset = (ByteSize32)44 };
        var vertexInput = new VkPipelineVertexInputStateCreateInfo
        {
            VertexBindingDescriptionCount = 1,
            VertexBindingDescriptions = &binding,
            VertexAttributeDescriptionCount = 6,
            VertexAttributeDescriptions = attributes,
        };
        var inputAssembly = new VkPipelineInputAssemblyStateCreateInfo { Topology = VkPrimitiveTopology.TriangleList };
        var viewportState = new VkPipelineViewportStateCreateInfo { ViewportCount = 1, ScissorCount = 1 };
        var rasterization = new VkPipelineRasterizationStateCreateInfo
        {
            PolygonMode = VkPolygonMode.Fill,
            CullMode = VkCullModeFlags.None,
            FrontFace = VkFrontFace.CounterClockwise,
            LineWidth = 1.0f,
        };
        var multisample = new VkPipelineMultisampleStateCreateInfo { RasterizationSamples = VkSampleCountFlags._1Bit };
        var blendAttachment = new VkPipelineColorBlendAttachmentState
        {
            BlendEnable = false,
            SrcColorBlendFactor = VkBlendFactor.One,
            DstColorBlendFactor = VkBlendFactor.Zero,
            ColorBlendOp = VkBlendOp.Add,
            SrcAlphaBlendFactor = VkBlendFactor.One,
            DstAlphaBlendFactor = VkBlendFactor.Zero,
            AlphaBlendOp = VkBlendOp.Add,
            ColorWriteMask = VkColorComponentFlags.RBit | VkColorComponentFlags.GBit | VkColorComponentFlags.BBit | VkColorComponentFlags.ABit,
        };
        var colorBlend = new VkPipelineColorBlendStateCreateInfo
        {
            LogicOp = VkLogicOp.Copy,
            AttachmentCount = 1,
            Attachments = &blendAttachment,
        };
        VkDynamicState* dynamicStates = stackalloc VkDynamicState[2]
        {
            VkDynamicState.Viewport,
            VkDynamicState.Scissor,
        };
        var dynamicState = new VkPipelineDynamicStateCreateInfo { DynamicStateCount = 2, DynamicStates = dynamicStates };
        var depthState = new VkPipelineDepthStencilStateCreateInfo
        {
            DepthTestEnable = true,
            DepthWriteEnable = true,
            DepthCompareOp = VkCompareOp.GreaterOrEqual,
            DepthBoundsTestEnable = false,
            StencilTestEnable = false,
        };

        _meshPipeline = _device.CreateGraphicsPipeline(
            default,
            new VkGraphicsPipelineCreateInfo
            {
                StageCount = 2,
                Stages = stages,
                VertexInputState = &vertexInput,
                InputAssemblyState = &inputAssembly,
                ViewportState = &viewportState,
                RasterizationState = &rasterization,
                MultisampleState = &multisample,
                DepthStencilState = &depthState,
                ColorBlendState = &colorBlend,
                DynamicState = &dynamicState,
                Layout = _sceneLayout,
                RenderPass = _renderPass,
                Subpass = 0,
                BasePipelineIndex = -1,
            },
            null);

        blendAttachment.BlendEnable = true;
        blendAttachment.SrcColorBlendFactor = VkBlendFactor.SrcAlpha;
        blendAttachment.DstColorBlendFactor = VkBlendFactor.OneMinusSrcAlpha;
        blendAttachment.SrcAlphaBlendFactor = VkBlendFactor.Zero;
        blendAttachment.DstAlphaBlendFactor = VkBlendFactor.One;
        depthState.DepthWriteEnable = false;
        _meshBlendPipeline = _device.CreateGraphicsPipeline(
            default,
            new VkGraphicsPipelineCreateInfo
            {
                StageCount = 2,
                Stages = stages,
                VertexInputState = &vertexInput,
                InputAssemblyState = &inputAssembly,
                ViewportState = &viewportState,
                RasterizationState = &rasterization,
                MultisampleState = &multisample,
                DepthStencilState = &depthState,
                ColorBlendState = &colorBlend,
                DynamicState = &dynamicState,
                Layout = _sceneLayout,
                RenderPass = _renderPass,
                Subpass = 0,
                BasePipelineIndex = -1,
            },
            null);
    }

    private void RecordMesh(CommandBuffer cb, int slot)
    {
        var scene = _scene;
        var vertexCount = scene?.MeshVertexCount ?? 0;
        var indexCount = scene?.MeshIndexCount ?? 0;
        if ((vertexCount == 0 || indexCount == 0) && (scene?.StaticDraws.Count ?? 0) == 0)
            return;

        cb.BindPipeline(VkPipelineBindPoint.Graphics, _meshPipeline);
        VkBuffer vertexBuffer = _meshBuffers[slot];
        cb.BindVertexBuffers(0, [vertexBuffer], [(ByteSize64)0]);
        cb.BindIndexBuffer(_meshIndexBuffers[slot], (ByteSize64)0, VkIndexType.UInt32);

        var push = BuildPush(scene!);
        push.Ox = scene!.SkyUp.X; push.Oy = scene.SkyUp.Y; push.Oz = scene.SkyUp.Z;
        push.HazeR = scene.SkyAmbient.X; push.HazeG = scene.SkyAmbient.Y; push.HazeB = scene.SkyAmbient.Z;
        push.Cx = scene.PadLight.X; push.Cy = scene.PadLight.Y; push.Cz = scene.PadLight.Z; push.SpinSin = scene.PadLightPower;
        cb.PushConstants(
            _sceneLayout,
            VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit,
            0,
            MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref push, 1)));
        var opaque = scene.MeshOpaqueCount;
        if (opaque > 0)
            cb.DrawIndexed(opaque, 1, 0, 0, 0);
        if (scene.StaticDraws.Count > 0)
        {
            DrawStatics(cb, scene);
            cb.BindVertexBuffers(0, [vertexBuffer], [(ByteSize64)0]);
            cb.BindIndexBuffer(_meshIndexBuffers[slot], (ByteSize64)0, VkIndexType.UInt32);
        }
        if (indexCount > opaque)
        {
            // Fumée : par-dessus, mêmes constantes.
            cb.BindPipeline(VkPipelineBindPoint.Graphics, _meshBlendPipeline);
            cb.DrawIndexed(indexCount - opaque, 1, opaque, 0, 0);
        }
    }

    // ------------------------------------------------------------------
    //  Capture
    // ------------------------------------------------------------------

    /// <summary>
    /// Copie l'image de swapchain qui vient d'être rendue vers un tampon lisible
    /// (enregistré après le render pass, avant la présentation).
    /// </summary>
    private (VkBuffer Buffer, VkDeviceMemory Memory)? RecordCapture(CommandBuffer cb, int imageIndex)
    {
        if (_capturePath is null)
            return null;

        var size = (ByteSize)((long)_extent.Width * _extent.Height * 4);
        var target = CreateCoherentBuffer(size, VkBufferUsageFlags.TransferDstBit);
        var image = _swapImages[imageIndex];
        var range = new VkImageSubresourceRange { AspectMask = VkImageAspectFlags.ColorBit, LevelCount = 1, LayerCount = 1 };

        cb.PipelineBarrier(
            VkPipelineStageFlags.ColorAttachmentOutputBit,
            VkPipelineStageFlags.TransferBit,
            VkDependencyFlags.None,
            [], [],
            [
                new VkImageMemoryBarrier
                {
                    SrcAccessMask = VkAccessFlags.ColorAttachmentWriteBit,
                    DstAccessMask = VkAccessFlags.TransferReadBit,
                    OldLayout = VkImageLayout.PresentSrcKHR,
                    NewLayout = VkImageLayout.TransferSrcOptimal,
                    SrcQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                    DstQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                    Image = image,
                    SubresourceRange = range,
                },
            ]);
        cb.CopyImageToBuffer(image, VkImageLayout.TransferSrcOptimal, target.Buffer,
        [
            new VkBufferImageCopy
            {
                ImageSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, LayerCount = 1 },
                ImageExtent = new VkExtent3D { Width = _extent.Width, Height = _extent.Height, Depth = 1 },
            },
        ]);
        cb.PipelineBarrier(
            VkPipelineStageFlags.TransferBit,
            VkPipelineStageFlags.BottomOfPipeBit,
            VkDependencyFlags.None,
            [], [],
            [
                new VkImageMemoryBarrier
                {
                    SrcAccessMask = VkAccessFlags.TransferReadBit,
                    DstAccessMask = VkAccessFlags.None,
                    OldLayout = VkImageLayout.TransferSrcOptimal,
                    NewLayout = VkImageLayout.PresentSrcKHR,
                    SrcQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                    DstQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                    Image = image,
                    SubresourceRange = range,
                },
            ]);
        return target;
    }

    /// <summary>Attend la frame, convertit en RGBA et écrit le PNG.</summary>
    private void FinishCapture((VkBuffer Buffer, VkDeviceMemory Memory) target, int slot)
    {
        _device.WaitForFence(_fences[slot], -1);
        var count = _extent.Width * _extent.Height * 4;
        var pixels = _device.MapMemory<byte>(target.Memory).AsSpan(count).ToArray();
        _device.UnmapMemory(target.Memory);
        _device.DestroyBuffer(target.Buffer, null);
        _device.FreeMemory(target.Memory, null);

        if (_surfaceFormat.Format is VkFormat.B8G8R8A8UNorm or VkFormat.B8G8R8A8SRGB)
            for (var i = 0; i < count; i += 4)
                (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
        for (var i = 3; i < count; i += 4)
            pixels[i] = 255;

        var path = _capturePath!;
        _capturePath = null;
        if (_captureWidth > 0 && _captureWidth < _extent.Width)
        {
            var (w, h, small) = Shrink(pixels, _extent.Width, _extent.Height, _captureWidth);
            Stb.WritePng(path, w, h, 4, small, w * 4);
        }
        else
            Stb.WritePng(path, _extent.Width, _extent.Height, 4, pixels, _extent.Width * 4);
        LastCapture = path;
        Console.WriteLine($"[apoapsis] capture : {path}");
    }

    /// <summary>
    /// Vignette RGBA de <paramref name="width"/> pixels de large en 16:9 : le centre de l'image source recadré à ce
    /// format, chaque pixel la moyenne de son bloc source.
    /// </summary>
    private static (int Width, int Height, byte[] Pixels) Shrink(byte[] rgba, int sw, int sh, int width)
    {
        var height = Math.Max(1, width * 9 / 16);
        var (cw, ch) = sw * 9 >= sh * 16 ? (sh * 16 / 9, sh) : (sw, sw * 9 / 16);
        var (ox, oy) = ((sw - cw) / 2, (sh - ch) / 2);
        var result = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            var (y0, y1) = (oy + y * ch / height, oy + Math.Max((y + 1) * ch / height, y * ch / height + 1));
            for (var x = 0; x < width; x++)
            {
                var (x0, x1) = (ox + x * cw / width, ox + Math.Max((x + 1) * cw / width, x * cw / width + 1));
                int r = 0, g = 0, b = 0, n = 0;
                for (var yy = y0; yy < y1; yy++)
                    for (var xx = x0; xx < x1; xx++)
                    {
                        var k = (yy * sw + xx) * 4;
                        (r, g, b, n) = (r + rgba[k], g + rgba[k + 1], b + rgba[k + 2], n + 1);
                    }
                var o = (y * width + x) * 4;
                (result[o], result[o + 1], result[o + 2], result[o + 3]) = ((byte)(r / n), (byte)(g / n), (byte)(b / n), 255);
            }
        }
        return (width, height, result);
    }
}
