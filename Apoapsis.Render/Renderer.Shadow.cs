using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Brutal;
using Brutal.Numerics;
using Brutal.Pointers;
using Brutal.ShaderCApi;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;

namespace Apoapsis.Render;

/// <summary>
/// Ombres projetées par le Soleil sur les maillages (vaisseau, complexe de lancement) et sur le terrain, par les
/// maillages et par le relief proche (tronçons de terrain à moins de la demi-largeur de la carte) :
/// carte de profondeur orthographique de 2048² rendue avant la passe principale autour du
/// vaisseau, et à côté (même texture, moitié droite) une carte lointaine de quelques kilomètres pour les
/// ombres du relief et des bâtiments plus loin (<see cref="SceneView.FarShadowSlot"/>). Son repère (centre, axes, demi-côté, profondeur) est rangé dans le dernier
/// élément du tampon des corps (<see cref="SceneView.ShadowSlot"/>), lu par shadow.vert et mesh.frag.
/// </summary>
public unsafe sealed partial class Renderer
{
    /// <summary>Côté de la carte d'ombre (pixels), choisi avant la création du moteur de rendu (réglage de qualité).</summary>
    public static int ShadowSize { get; set; } = 2048;

    private VkImage _shadowImage;
    private VkDeviceMemory _shadowMemory;
    private VkImageView _shadowView;
    private VkRenderPass _shadowPass;
    private VkFramebuffer _shadowFramebuffer;
    private VkPipeline _shadowPipeline;
    private VkShaderModule _shadowVsModule;
    private VkPipeline _terrainShadowPipeline, _farTerrainShadowPipeline;
    private VkShaderModule _terrainShadowVsModule, _farTerrainShadowVsModule;
    private VkSampler _shadowSampler;

    private void CreateShadowResources()
    {
        (_shadowImage, _shadowMemory, _shadowView) = CreateAttachment(
            VkFormat.D32SFloat, VkImageUsageFlags.DepthStencilAttachmentBit | VkImageUsageFlags.SampledBit, VkImageAspectFlags.DepthBit,
            ShadowSize * 2, ShadowSize);

        var attachment = new VkAttachmentDescription
        {
            Format = VkFormat.D32SFloat,
            Samples = VkSampleCountFlags._1Bit,
            LoadOp = VkAttachmentLoadOp.Clear,
            StoreOp = VkAttachmentStoreOp.Store,
            StencilLoadOp = VkAttachmentLoadOp.DontCare,
            StencilStoreOp = VkAttachmentStoreOp.DontCare,
            InitialLayout = VkImageLayout.Undefined,
            FinalLayout = VkImageLayout.ShaderReadOnlyOptimal,
        };
        var depthReference = new VkAttachmentReference { Attachment = 0, Layout = VkImageLayout.DepthStencilAttachmentOptimal };
        var subpass = new VkSubpassDescription { PipelineBindPoint = VkPipelineBindPoint.Graphics, DepthStencilAttachment = &depthReference };
        VkSubpassDependency* dependencies = stackalloc VkSubpassDependency[2];
        dependencies[0] = new VkSubpassDependency
        {
            SrcSubpass = VK.SUBPASS_EXTERNAL,
            DstSubpass = 0,
            SrcStageMask = VkPipelineStageFlags.FragmentShaderBit,
            DstStageMask = VkPipelineStageFlags.EarlyFragmentTestsBit,
            SrcAccessMask = VkAccessFlags.ShaderReadBit,
            DstAccessMask = VkAccessFlags.DepthStencilAttachmentWriteBit,
        };
        dependencies[1] = new VkSubpassDependency
        {
            SrcSubpass = 0,
            DstSubpass = VK.SUBPASS_EXTERNAL,
            SrcStageMask = VkPipelineStageFlags.LateFragmentTestsBit,
            DstStageMask = VkPipelineStageFlags.FragmentShaderBit,
            SrcAccessMask = VkAccessFlags.DepthStencilAttachmentWriteBit,
            DstAccessMask = VkAccessFlags.ShaderReadBit,
        };
        _shadowPass = _device.CreateRenderPass(
            new VkRenderPassCreateInfo
            {
                AttachmentCount = 1,
                Attachments = &attachment,
                SubpassCount = 1,
                Subpasses = &subpass,
                DependencyCount = 2,
                Dependencies = dependencies,
            },
            null);
        var view = _shadowView;
        _shadowFramebuffer = _device.CreateFramebuffer(
            new VkFramebufferCreateInfo
            {
                RenderPass = _shadowPass,
                AttachmentCount = 1,
                Attachments = &view,
                Width = ShadowSize * 2,
                Height = ShadowSize,
                Layers = 1,
            },
            null);

        // Lisible avant le premier rendu (aucune ombre tant que rien n'est dessiné).
        SubmitOnce(cb => cb.PipelineBarrier(
            VkPipelineStageFlags.TopOfPipeBit,
            VkPipelineStageFlags.FragmentShaderBit,
            VkDependencyFlags.None,
            [], [],
            [
                new VkImageMemoryBarrier
                {
                    SrcAccessMask = VkAccessFlags.None,
                    DstAccessMask = VkAccessFlags.ShaderReadBit,
                    OldLayout = VkImageLayout.Undefined,
                    NewLayout = VkImageLayout.ShaderReadOnlyOptimal,
                    SrcQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                    DstQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                    Image = _shadowImage,
                    SubresourceRange = new VkImageSubresourceRange { AspectMask = VkImageAspectFlags.DepthBit, LevelCount = 1, LayerCount = 1 },
                },
            ]));

        _shadowSampler = _device.CreateSampler(
            new VkSamplerCreateInfo
            {
                MagFilter = VkFilter.Nearest,
                MinFilter = VkFilter.Nearest,
                MipmapMode = VkSamplerMipmapMode.Nearest,
                AddressModeU = VkSamplerAddressMode.ClampToEdge,
                AddressModeV = VkSamplerAddressMode.ClampToEdge,
                AddressModeW = VkSamplerAddressMode.ClampToEdge,
            },
            null);

        var vs = ShaderCompiler.CompileToSpirV(Path.Combine(AppContext.BaseDirectory, "shaders", "shadow.vert"), ShaderKind.VertexShader);
        fixed (byte* pVs = vs)
        {
            var info = new VkShaderModuleCreateInfo { CodeSize = (ByteSize64)(ulong)vs.Length, Code = (int*)pVs };
            _shadowVsModule = _device.CreateShaderModule(in info, null);
        }
        var terrainPath = Path.Combine(AppContext.BaseDirectory, "shaders", "terrain_shadow.vert");
        _terrainShadowVsModule = VertexModule(ShaderCompiler.CompileToSpirV(terrainPath, ShaderKind.VertexShader));
        // Carte lointaine : même shader, emplacement du repère changé. Choisir l'emplacement à l'exécution (push,
        // instance) noircissait toute la carte proche sur le GPU Intel ; une constante par variante est sûre.
        var farPath = Path.Combine(Path.GetTempPath(), $"apoapsis-terrain_shadow_far-{Environment.ProcessId}.vert");
        File.WriteAllText(farPath, File.ReadAllText(terrainPath).Replace("const int SHADOW = 1023;", $"const int SHADOW = {SceneView.FarShadowSlot};"));
        try
        {
            _farTerrainShadowVsModule = VertexModule(ShaderCompiler.CompileToSpirV(farPath, ShaderKind.VertexShader));
        }
        finally
        {
            File.Delete(farPath);
        }
    }

    private VkShaderModule VertexModule(byte[] spirv)
    {
        fixed (byte* p = spirv)
        {
            var info = new VkShaderModuleCreateInfo { CodeSize = (ByteSize64)(ulong)spirv.Length, Code = (int*)p };
            return _device.CreateShaderModule(in info, null);
        }
    }

    private void CreateShadowPipeline()
    {
        // Maillages : position, et « local » où une peau statique range ses influences (voir mesh.vert).
        var meshAttributes = stackalloc VkVertexInputAttributeDescription[2];
        meshAttributes[0] = new VkVertexInputAttributeDescription { Location = 0, Binding = 0, Format = VkFormat.R32G32B32SFloat, Offset = (ByteSize32)0 };
        meshAttributes[1] = new VkVertexInputAttributeDescription { Location = 1, Binding = 0, Format = VkFormat.R32G32B32SFloat, Offset = (ByteSize32)28 };
        _shadowPipeline = CreateShadowPipeline(_shadowVsModule, MeshVertex.Stride, meshAttributes, 2);
        // Terrain : mêmes sommets que terrain.vert (position, normale et matière, géomorphing).
        var terrainAttributes = stackalloc VkVertexInputAttributeDescription[3];
        terrainAttributes[0] = new VkVertexInputAttributeDescription { Location = 0, Binding = 0, Format = VkFormat.R32G32B32SFloat, Offset = (ByteSize32)0 };
        terrainAttributes[1] = new VkVertexInputAttributeDescription { Location = 1, Binding = 0, Format = VkFormat.R8G8B8A8SNorm, Offset = (ByteSize32)12 };
        terrainAttributes[2] = new VkVertexInputAttributeDescription { Location = 2, Binding = 0, Format = VkFormat.R32G32SFloat, Offset = (ByteSize32)16 };
        _terrainShadowPipeline = CreateShadowPipeline(_terrainShadowVsModule, TerrainVertex.Stride, terrainAttributes, 3);
        _farTerrainShadowPipeline = CreateShadowPipeline(_farTerrainShadowVsModule, TerrainVertex.Stride, terrainAttributes, 3);
    }

    private VkPipeline CreateShadowPipeline(VkShaderModule module, int stride, VkVertexInputAttributeDescription* attributes, int attributeCount)
    {
        var main = "main\0"u8;
        var pMain = (byte*)Unsafe.AsPointer(ref MemoryMarshal.GetReference(main));
        var stage = new VkPipelineShaderStageCreateInfo { Stage = VkShaderStageFlags.VertexBit, Module = module, Name = pMain };
        var binding = new VkVertexInputBindingDescription { Binding = 0, Stride = (ByteSize32)stride, InputRate = VkVertexInputRate.Vertex };
        var vertexInput = new VkPipelineVertexInputStateCreateInfo
        {
            VertexBindingDescriptionCount = 1,
            VertexBindingDescriptions = &binding,
            VertexAttributeDescriptionCount = attributeCount,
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
            DepthBiasEnable = true,
            DepthBiasConstantFactor = 1.5f,
            DepthBiasSlopeFactor = 2.0f,
        };
        var multisample = new VkPipelineMultisampleStateCreateInfo { RasterizationSamples = VkSampleCountFlags._1Bit };
        var colorBlend = new VkPipelineColorBlendStateCreateInfo { LogicOp = VkLogicOp.Copy, AttachmentCount = 0 };
        VkDynamicState* dynamicStates = stackalloc VkDynamicState[2] { VkDynamicState.Viewport, VkDynamicState.Scissor };
        var dynamicState = new VkPipelineDynamicStateCreateInfo { DynamicStateCount = 2, DynamicStates = dynamicStates };
        var depthState = new VkPipelineDepthStencilStateCreateInfo
        {
            DepthTestEnable = true,
            DepthWriteEnable = true,
            DepthCompareOp = VkCompareOp.LessOrEqual,
        };
        return _device.CreateGraphicsPipeline(
            default,
            new VkGraphicsPipelineCreateInfo
            {
                StageCount = 1,
                Stages = &stage,
                VertexInputState = &vertexInput,
                InputAssemblyState = &inputAssembly,
                ViewportState = &viewportState,
                RasterizationState = &rasterization,
                MultisampleState = &multisample,
                DepthStencilState = &depthState,
                ColorBlendState = &colorBlend,
                DynamicState = &dynamicState,
                Layout = _sceneLayout,
                RenderPass = _shadowPass,
                Subpass = 0,
                BasePipelineIndex = -1,
            },
            null);
    }

    private void DestroyShadowResources()
    {
        _device.DestroyShaderModule(_shadowVsModule, null);
        _device.DestroyShaderModule(_terrainShadowVsModule, null);
        _device.DestroyShaderModule(_farTerrainShadowVsModule, null);
        _device.DestroySampler(_shadowSampler, null);
        _device.DestroyFramebuffer(_shadowFramebuffer, null);
        _device.DestroyRenderPass(_shadowPass, null);
        _device.DestroyImageView(_shadowView, null);
        _device.DestroyImage(_shadowImage, null);
        _device.FreeMemory(_shadowMemory, null);
    }

    /// <summary>Passe d'ombre (avant la passe principale) : les maillages vus du Soleil.</summary>
    private void RecordShadow(CommandBuffer cb, int slot)
    {
        var scene = _scene;
        var clear = new VkClearValue { DepthStencil = new VkClearDepthStencilValue { Depth = 1f } };
        cb.BeginRenderPass(new VkRenderPassBeginInfo
        {
            RenderPass = _shadowPass,
            Framebuffer = _shadowFramebuffer,
            RenderArea = new VkRect2D { Extent = new VkExtent2D { Width = ShadowSize * 2, Height = ShadowSize } },
            ClearValueCount = 1,
            ClearValues = &clear,
        }, VkSubpassContents.Inline);

        var indexCount = scene?.MeshOpaqueCount ?? 0;
        if (scene is not null && scene.ShadowExtent > 0f && (indexCount > 0 || scene.StaticDraws.Count > 0 || scene.TerrainDraws.Count > 0))
        {
            // Carte proche à gauche, lointaine à droite ; push.HazeDensity dit à shadow.vert laquelle (0 ou 1),
            // le terrain a un pipeline par carte.
            for (var cascade = 0; cascade < (scene.FarShadowExtent > 0f ? 2 : 1); cascade++)
            {
                cb.BindPipeline(VkPipelineBindPoint.Graphics, _shadowPipeline);
                cb.SetViewport(0, [new VkViewport { X = cascade * ShadowSize, Width = ShadowSize, Height = ShadowSize, MaxDepth = 1f }]);
                cb.SetScissor(0, [new VkRect2D { Offset = new VkOffset2D { X = cascade * ShadowSize }, Extent = new VkExtent2D { Width = ShadowSize, Height = ShadowSize } }]);
                cb.BindDescriptorSets(VkPipelineBindPoint.Graphics, _sceneLayout, 0, [_bodiesSets[slot], _textureSet], []);
                VkBuffer vertexBuffer = _meshBuffers[slot];
                cb.BindVertexBuffers(0, [vertexBuffer], [(ByteSize64)0]);
                cb.BindIndexBuffer(_meshIndexBuffers[slot], (ByteSize64)0, VkIndexType.UInt32);
                var push = BuildPush(scene);
                push.HazeDensity = cascade;
                cb.PushConstants(_sceneLayout, VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit, 0,
                    MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref push, 1)));
                if (indexCount > 0)
                    cb.DrawIndexed(indexCount, 1, 0, 0, 0);
                DrawStatics(cb, scene, shadowPass: true);
                RecordTerrainShadow(cb, scene, cascade);
            }
        }
        cb.EndRenderPass();
    }

    /// <summary>
    /// Relief proche dans la carte d'ombre : les tronçons dont le centre est à moins de 1,5 demi-largeur de carte
    /// (plus 200 m, la diagonale d'un tronçon fin) de son centre ; les autres sont hors de la carte.
    /// </summary>
    private void RecordTerrainShadow(CommandBuffer cb, SceneView scene, int cascade)
    {
        if (scene.TerrainDraws.Count == 0)
            return;
        cb.BindPipeline(VkPipelineBindPoint.Graphics, cascade == 0 ? _terrainShadowPipeline : _farTerrainShadowPipeline);
        VkBuffer vertexBuffer = _arenaVertexBuffer;
        cb.BindVertexBuffers(0, [vertexBuffer], [(ByteSize64)0]);
        cb.BindIndexBuffer(_arenaIndexBuffer, (ByteSize64)0, VkIndexType.UInt16);
        var push = BuildPush(scene);
        push.SpinCos = scene.TerrainSpinCos;
        push.SpinSin = scene.TerrainSpinSin;
        var frame = cascade == 0 ? scene.ShadowFrame : scene.FarShadowFrame;
        var reach = (cascade == 0 ? scene.ShadowExtent : scene.FarShadowExtent) * 1.5f + 0.2f;
        foreach (var draw in scene.TerrainDraws)
        {
            if (!_chunkSlots.TryGetValue(draw.ChunkId, out var slot))
                continue;
            var (dx, dy, dz) = (draw.Ox - frame.Px, draw.Oy - frame.Py, draw.Oz - frame.Pz);
            if (dx * dx + dy * dy + dz * dz > reach * reach)
                continue;
            push.Ox = draw.Ox; push.Oy = draw.Oy; push.Oz = draw.Oz;
            push.Cx = draw.Cx; push.Cy = draw.Cy; push.Cz = draw.Cz;
            cb.PushConstants(_sceneLayout, VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit, 0,
                MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref push, 1)));
            cb.DrawIndexed(slot.IndexCount, 1, slot.Index, slot.Vertex, 0);
        }
    }
}
