using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Brutal;
using Brutal.ImGuiApi;
using Brutal.ImGuiApi.Backends;
using Brutal.Numerics;
using Brutal.Pointers;
using Brutal.ShaderCApi;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;

namespace Apoapsis.Render;

/// <summary>
/// Cockpit IVA : la toile de la planche de bord et l'intérieur 3D.
///
/// La toile a son propre contexte ImGui (taille d'affichage = la toile, souris =
/// curseur projeté sur la planche) et son propre backend Vulkan officiel, construit
/// sur un render pass hors écran : ses commandes sont rendues dans une image
/// plaquée ensuite sur la planche 3D (set 1, binding 2). (Une fenêtre du contexte
/// principal placée hors de l'écran ne marche pas : ImGui découpe toute fenêtre
/// racine au viewport.)
///
/// L'intérieur est dessiné en dernier, profondeur effacée, avec un plan proche à
/// 2 cm : le monde ne se voit plus qu'à travers les hublots.
/// </summary>
public unsafe sealed partial class Renderer
{
    private VkImage _canvasImage;
    private VkDeviceMemory _canvasMemory;
    private VkImageView _canvasView;
    private VkImage _canvasDepth;
    private VkDeviceMemory _canvasDepthMemory;
    private VkImageView _canvasDepthView;
    private VkRenderPass _canvasPass;
    private VkFramebuffer _canvasFramebuffer;

    private ImGuiContextPtr _canvasContext;
    private VulkanBackend? _canvasBackend;
    private ImDrawDataPtr _canvasDrawData;
    private bool _canvasFrameReady;
    private ImGuiContextPtr _mainContext;

    private VkPipeline _cockpitPipeline;
    private VkPipeline _cockpitGlassPipeline;
    private VkShaderModule _cockpitVsModule;
    private VkShaderModule _cockpitFsModule;
    private readonly VkBuffer[] _cockpitBuffers = new VkBuffer[FramesInFlight];
    private readonly VkDeviceMemory[] _cockpitMemory = new VkDeviceMemory[FramesInFlight];
    private readonly Ptr<CockpitVertex>[] _cockpitMapped = new Ptr<CockpitVertex>[FramesInFlight];
    private readonly VkBuffer[] _cockpitIndexBuffers = new VkBuffer[FramesInFlight];
    private readonly VkDeviceMemory[] _cockpitIndexMemory = new VkDeviceMemory[FramesInFlight];
    private readonly Ptr<uint>[] _cockpitIndexMapped = new Ptr<uint>[FramesInFlight];

    /// <summary>Toile et buffers du cockpit (après la swapchain : même format de couleur).</summary>
    private void CreateCanvas()
    {
        var w = SceneView.CanvasWidth;
        var h = SceneView.CanvasHeight;

        (_canvasImage, _canvasMemory, _canvasView) = CreateAttachment(
            _surfaceFormat.Format, VkImageUsageFlags.ColorAttachmentBit | VkImageUsageFlags.SampledBit, VkImageAspectFlags.ColorBit, w, h);
        (_canvasDepth, _canvasDepthMemory, _canvasDepthView) = CreateAttachment(
            VkFormat.D32SFloat, VkImageUsageFlags.DepthStencilAttachmentBit, VkImageAspectFlags.DepthBit, w, h);

        // Même structure que le render pass principal (compatibilité du pipeline ImGui) ;
        // seule la disposition finale change : la toile est ensuite lue par un shader.
        VkAttachmentDescription* attachments = stackalloc VkAttachmentDescription[2];
        attachments[0] = new VkAttachmentDescription
        {
            Format = _surfaceFormat.Format,
            Samples = VkSampleCountFlags._1Bit,
            LoadOp = VkAttachmentLoadOp.Clear,
            StoreOp = VkAttachmentStoreOp.Store,
            StencilLoadOp = VkAttachmentLoadOp.DontCare,
            StencilStoreOp = VkAttachmentStoreOp.DontCare,
            InitialLayout = VkImageLayout.Undefined,
            FinalLayout = VkImageLayout.ShaderReadOnlyOptimal,
        };
        attachments[1] = new VkAttachmentDescription
        {
            Format = VkFormat.D32SFloat,
            Samples = VkSampleCountFlags._1Bit,
            LoadOp = VkAttachmentLoadOp.Clear,
            StoreOp = VkAttachmentStoreOp.DontCare,
            StencilLoadOp = VkAttachmentLoadOp.DontCare,
            StencilStoreOp = VkAttachmentStoreOp.DontCare,
            InitialLayout = VkImageLayout.Undefined,
            FinalLayout = VkImageLayout.DepthStencilAttachmentOptimal,
        };
        var colorReference = new VkAttachmentReference { Attachment = 0, Layout = VkImageLayout.ColorAttachmentOptimal };
        var depthReference = new VkAttachmentReference { Attachment = 1, Layout = VkImageLayout.DepthStencilAttachmentOptimal };
        var subpass = new VkSubpassDescription
        {
            PipelineBindPoint = VkPipelineBindPoint.Graphics,
            ColorAttachmentCount = 1,
            ColorAttachments = &colorReference,
            DepthStencilAttachment = &depthReference,
        };
        VkSubpassDependency* dependencies = stackalloc VkSubpassDependency[2];
        dependencies[0] = new VkSubpassDependency
        {
            SrcSubpass = VK.SUBPASS_EXTERNAL,
            DstSubpass = 0,
            SrcStageMask = VkPipelineStageFlags.FragmentShaderBit,
            DstStageMask = VkPipelineStageFlags.ColorAttachmentOutputBit,
            SrcAccessMask = VkAccessFlags.ShaderReadBit,
            DstAccessMask = VkAccessFlags.ColorAttachmentWriteBit,
        };
        dependencies[1] = new VkSubpassDependency
        {
            SrcSubpass = 0,
            DstSubpass = VK.SUBPASS_EXTERNAL,
            SrcStageMask = VkPipelineStageFlags.ColorAttachmentOutputBit,
            DstStageMask = VkPipelineStageFlags.FragmentShaderBit,
            SrcAccessMask = VkAccessFlags.ColorAttachmentWriteBit,
            DstAccessMask = VkAccessFlags.ShaderReadBit,
        };
        _canvasPass = _device.CreateRenderPass(
            new VkRenderPassCreateInfo
            {
                AttachmentCount = 2,
                Attachments = attachments,
                SubpassCount = 1,
                Subpasses = &subpass,
                DependencyCount = 2,
                Dependencies = dependencies,
            },
            null);

        VkImageView* views = stackalloc VkImageView[2];
        views[0] = _canvasView;
        views[1] = _canvasDepthView;
        _canvasFramebuffer = _device.CreateFramebuffer(
            new VkFramebufferCreateInfo
            {
                RenderPass = _canvasPass,
                AttachmentCount = 2,
                Attachments = views,
                Width = w,
                Height = h,
                Layers = 1,
            },
            null);

        // Première lecture possible avant tout rendu : on passe l'image en lecture.
        var range = new VkImageSubresourceRange { AspectMask = VkImageAspectFlags.ColorBit, LevelCount = 1, LayerCount = 1 };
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
                    Image = _canvasImage,
                    SubresourceRange = range,
                },
            ]));

        var baseDir = AppContext.BaseDirectory;
        var vs = ShaderCompiler.CompileToSpirV(Path.Combine(baseDir, "shaders", "cockpit.vert"), ShaderKind.VertexShader);
        var fs = ShaderCompiler.CompileToSpirV(Path.Combine(baseDir, "shaders", "cockpit.frag"), ShaderKind.FragmentShader);
        fixed (byte* pVs = vs)
        fixed (byte* pFs = fs)
        {
            var vsInfo = new VkShaderModuleCreateInfo { CodeSize = (ByteSize64)(ulong)vs.Length, Code = (int*)pVs };
            var fsInfo = new VkShaderModuleCreateInfo { CodeSize = (ByteSize64)(ulong)fs.Length, Code = (int*)pFs };
            _cockpitVsModule = _device.CreateShaderModule(in vsInfo, null);
            _cockpitFsModule = _device.CreateShaderModule(in fsInfo, null);
        }

        for (var i = 0; i < FramesInFlight; i++)
        {
            (_cockpitBuffers[i], _cockpitMemory[i]) = CreateCoherentBuffer(
                (ByteSize)(SceneView.MaxCockpitVertices * CockpitVertex.Stride), VkBufferUsageFlags.VertexBufferBit);
            _cockpitMapped[i] = _device.MapMemory<CockpitVertex>(_cockpitMemory[i]);
            (_cockpitIndexBuffers[i], _cockpitIndexMemory[i]) = CreateCoherentBuffer(
                (ByteSize)(SceneView.MaxCockpitIndices * sizeof(uint)), VkBufferUsageFlags.IndexBufferBit);
            _cockpitIndexMapped[i] = _device.MapMemory<uint>(_cockpitIndexMemory[i]);
        }
    }

    private (VkImage Image, VkDeviceMemory Memory, VkImageView View) CreateAttachment(
        VkFormat format, VkImageUsageFlags usage, VkImageAspectFlags aspect, int width, int height)
    {
        var image = _device.CreateImage(
            new VkImageCreateInfo
            {
                ImageType = VkImageType._2D,
                Format = format,
                Extent = new VkExtent3D { Width = width, Height = height, Depth = 1 },
                MipLevels = 1,
                ArrayLayers = 1,
                Samples = VkSampleCountFlags._1Bit,
                Tiling = VkImageTiling.Optimal,
                Usage = usage,
                SharingMode = VkSharingMode.Exclusive,
                InitialLayout = VkImageLayout.Undefined,
            },
            null);
        var requirements = _device.GetImageMemoryRequirements(image);
        var memory = _device.AllocateMemory(
            new VkMemoryAllocateInfo
            {
                AllocationSize = requirements.Size,
                MemoryTypeIndex = _physicalDevice.FindMemoryType(requirements.MemoryTypeBits, VkMemoryPropertyFlags.DeviceLocalBit),
            },
            null);
        _device.BindImageMemory(image, memory, ByteSize.Zero);
        var view = _device.CreateImageView(
            new VkImageViewCreateInfo
            {
                Image = image,
                ViewType = VkImageViewType._2D,
                Format = format,
                SubresourceRange = new VkImageSubresourceRange { AspectMask = aspect, LevelCount = 1, LayerCount = 1 },
            },
            null);
        return (image, memory, view);
    }

    private void DestroyCanvas()
    {
        _device.DestroyFramebuffer(_canvasFramebuffer, null);
        _device.DestroyRenderPass(_canvasPass, null);
        _device.DestroyImageView(_canvasView, null);
        _device.DestroyImage(_canvasImage, null);
        _device.FreeMemory(_canvasMemory, null);
        _device.DestroyImageView(_canvasDepthView, null);
        _device.DestroyImage(_canvasDepth, null);
        _device.FreeMemory(_canvasDepthMemory, null);
        _device.DestroyShaderModule(_cockpitVsModule, null);
        _device.DestroyShaderModule(_cockpitFsModule, null);
        for (var i = 0; i < FramesInFlight; i++)
        {
            _device.DestroyBuffer(_cockpitBuffers[i], null);
            _device.FreeMemory(_cockpitMemory[i], null);
            _device.DestroyBuffer(_cockpitIndexBuffers[i], null);
            _device.FreeMemory(_cockpitIndexMemory[i], null);
        }
    }

    /// <summary>Contexte ImGui et backend Vulkan de la toile (après le contexte principal).</summary>
    private void CreateCanvasUi()
    {
        _mainContext = ImGui.GetCurrentContext();
        _canvasContext = ImGui.CreateContext(default);
        ImGui.SetCurrentContext(_canvasContext);
        var io = ImGui.GetIO();
        io.IniFilename = default; // pas de imgui.ini pour la toile
        io.DisplaySize = new float2(SceneView.CanvasWidth, SceneView.CanvasHeight);
        ImGui.StyleColorsDark();
        _canvasBackend = new VulkanBackend(new VulkanBackend.CreateInfo
        {
            Device = _device,
            GraphicsQueue = _graphicsQueue,
            RenderPass = _canvasPass,
            SubPass = 0,
            MinImageCount = _minImageCount,
            ImageCount = Math.Max(_minImageCount, 2 * FramesInFlight),
            SampleCount = VkSampleCountFlags._1Bit,
            DescriptorPoolSize = 64,
        });
        ImGui.SetCurrentContext(_mainContext);
    }

    private void DestroyCanvasUi()
    {
        if (_canvasBackend is null)
            return;
        ImGui.SetCurrentContext(_canvasContext);
        _canvasBackend.Dispose();
        _canvasBackend = null;
        ImGui.DestroyContext(_canvasContext);
        ImGui.SetCurrentContext(_mainContext);
    }

    /// <summary>
    /// Ouvre une frame ImGui sur la toile (le code de la planche dessine ensuite
    /// avec l'API ImGui habituelle). <paramref name="mouse"/> : pixel visé sur la
    /// toile, null si le curseur n'est pas sur la planche.
    /// </summary>
    public void BeginCanvasFrame(float2? mouse, bool leftDown, float deltaTime)
    {
        ImGui.SetCurrentContext(_canvasContext);
        var io = ImGui.GetIO();
        io.DisplaySize = new float2(SceneView.CanvasWidth, SceneView.CanvasHeight);
        io.DeltaTime = deltaTime > 0f ? deltaTime : 1f / 60f;
        var pos = mouse ?? new float2(-float.MaxValue, -float.MaxValue);
        io.AddMousePosEvent(pos.X, pos.Y);
        io.AddMouseButtonEvent(0, leftDown && mouse is not null);
        _canvasBackend!.NewFrame();
        ImGui.NewFrame();
    }

    /// <summary>Clôt la frame de la toile et revient au contexte principal.</summary>
    public void EndCanvasFrame()
    {
        ImGui.Render();
        _canvasDrawData = ImGui.GetDrawData();
        _canvasFrameReady = true;
        ImGui.SetCurrentContext(_mainContext);
    }

    /// <summary>Rend la toile dans l'image hors écran (avant le render pass principal).</summary>
    private void RenderCanvas(CommandBuffer cb)
    {
        if (!_canvasFrameReady || _scene?.CanvasOrigin is null)
            return;
        _canvasFrameReady = false;

        VkClearValue* clears = stackalloc VkClearValue[2];
        clears[0].Color = new VkClearColorValue { Float32 = new float4(0.06f, 0.065f, 0.07f, 1f) };
        clears[1].DepthStencil = new VkClearDepthStencilValue { Depth = 1f, Stencil = 0 };
        var info = new VkRenderPassBeginInfo
        {
            RenderPass = _canvasPass,
            Framebuffer = _canvasFramebuffer,
            RenderArea = new VkRect2D { Extent = new VkExtent2D { Width = SceneView.CanvasWidth, Height = SceneView.CanvasHeight } },
            ClearValueCount = 2,
            ClearValues = clears,
        };
        cb.BeginRenderPass(in info, VkSubpassContents.Inline);

        // Le backend lit ses données dans le contexte courant : celui de la toile.
        ImGui.SetCurrentContext(_canvasContext);
        _canvasBackend!.RenderDrawData(_canvasDrawData, cb);
        ImGui.SetCurrentContext(_mainContext);

        cb.EndRenderPass();
    }

    /// <summary>
    /// Pipeline de l'intérieur : sommets en mètres, profondeur inversée (plan proche 2 cm).
    /// Variante vitres : mélange alpha, sans écriture de profondeur.
    /// </summary>
    private VkPipeline CreateCockpitPipeline(bool glass)
    {
        var main = "main\0"u8;
        var pMain = (byte*)Unsafe.AsPointer(ref MemoryMarshal.GetReference(main));

        VkPipelineShaderStageCreateInfo* stages = stackalloc VkPipelineShaderStageCreateInfo[2];
        stages[0] = new VkPipelineShaderStageCreateInfo { Stage = VkShaderStageFlags.VertexBit, Module = _cockpitVsModule, Name = pMain };
        stages[1] = new VkPipelineShaderStageCreateInfo { Stage = VkShaderStageFlags.FragmentBit, Module = _cockpitFsModule, Name = pMain };

        VkVertexInputBindingDescription binding = new()
        {
            Binding = 0,
            Stride = (ByteSize32)CockpitVertex.Stride,
            InputRate = VkVertexInputRate.Vertex,
        };
        VkVertexInputAttributeDescription* attributes = stackalloc VkVertexInputAttributeDescription[5];
        attributes[0] = new VkVertexInputAttributeDescription { Location = 0, Binding = 0, Format = VkFormat.R32G32B32SFloat, Offset = (ByteSize32)0 };
        attributes[1] = new VkVertexInputAttributeDescription { Location = 1, Binding = 0, Format = VkFormat.R32G32B32SFloat, Offset = (ByteSize32)12 };
        attributes[2] = new VkVertexInputAttributeDescription { Location = 2, Binding = 0, Format = VkFormat.R32G32SFloat, Offset = (ByteSize32)24 };
        attributes[3] = new VkVertexInputAttributeDescription { Location = 3, Binding = 0, Format = VkFormat.R8G8B8A8UNorm, Offset = (ByteSize32)32 };
        attributes[4] = new VkVertexInputAttributeDescription { Location = 4, Binding = 0, Format = VkFormat.R32SFloat, Offset = (ByteSize32)36 };
        var vertexInput = new VkPipelineVertexInputStateCreateInfo
        {
            VertexBindingDescriptionCount = 1,
            VertexBindingDescriptions = &binding,
            VertexAttributeDescriptionCount = 5,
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
            BlendEnable = glass,
            SrcColorBlendFactor = glass ? VkBlendFactor.SrcAlpha : VkBlendFactor.One,
            DstColorBlendFactor = glass ? VkBlendFactor.OneMinusSrcAlpha : VkBlendFactor.Zero,
            ColorBlendOp = VkBlendOp.Add,
            SrcAlphaBlendFactor = VkBlendFactor.One,
            DstAlphaBlendFactor = glass ? VkBlendFactor.OneMinusSrcAlpha : VkBlendFactor.Zero,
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
            DepthWriteEnable = !glass,
            DepthCompareOp = VkCompareOp.GreaterOrEqual,
            DepthBoundsTestEnable = false,
            StencilTestEnable = false,
        };

        return _device.CreateGraphicsPipeline(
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

    /// <summary>Intérieur du cockpit : profondeur effacée puis dessin (après le monde, avant ImGui).</summary>
    private void RecordCockpit(CommandBuffer cb, int slot)
    {
        var scene = _scene;
        var vertexCount = scene?.CockpitVertexCount ?? 0;
        var indexCount = scene?.CockpitIndexCount ?? 0;
        if (vertexCount == 0 || indexCount == 0)
            return;

        scene!.CockpitVertices.AsSpan(0, vertexCount).CopyTo(_cockpitMapped[slot].AsSpan(vertexCount));
        scene.CockpitIndices.AsSpan(0, indexCount).CopyTo(_cockpitIndexMapped[slot].AsSpan(indexCount));

        // Le monde est déjà dessiné : on repart d'une profondeur vide (0 = infini).
        var clear = new VkClearAttachment
        {
            AspectMask = VkImageAspectFlags.DepthBit,
            ClearValue = new VkClearValue { DepthStencil = new VkClearDepthStencilValue { Depth = 0f } },
        };
        var rect = new VkClearRect { Rect = new VkRect2D { Extent = _passExtent }, LayerCount = 1 };
        cb.ClearAttachments([clear], [rect]);

        cb.BindPipeline(VkPipelineBindPoint.Graphics, _cockpitPipeline);
        VkBuffer vertexBuffer = _cockpitBuffers[slot];
        cb.BindVertexBuffers(0, [vertexBuffer], [(ByteSize64)0]);
        cb.BindIndexBuffer(_cockpitIndexBuffers[slot], (ByteSize64)0, VkIndexType.UInt32);

        var push = BuildPush(scene);
        // Poste fourni dans le repère de la pièce autour de l'œil : visée, haut et Soleil
        // y sont ramenés (la cabine ne tourne plus côté CPU à chaque image).
        if (scene.CockpitLocal)
        {
            var inv = System.Numerics.Quaternion.Normalize(new System.Numerics.Quaternion(
                -scene.CockpitSpinX, -scene.CockpitSpinY, -scene.CockpitSpinZ, scene.CockpitSpinW));
            var f = System.Numerics.Vector3.Transform(new System.Numerics.Vector3(push.Fx, push.Fy, push.Fz), inv);
            push.Fx = f.X;
            push.Fy = f.Y;
            push.Fz = f.Z;
            var u = System.Numerics.Vector3.Transform(new System.Numerics.Vector3(push.Ux, push.Uy, push.Uz), inv);
            push.Ux = u.X;
            push.Uy = u.Y;
            push.Uz = u.Z;
        }
        // Direction du Soleil dans le même repère (lampes de cabine inchangées).
        if (scene.Bodies is [{ } star, ..] && (star.Px != 0f || star.Py != 0f || star.Pz != 0f))
        {
            var len = MathF.Sqrt(star.Px * star.Px + star.Py * star.Py + star.Pz * star.Pz);
            var sun = new System.Numerics.Vector3(star.Px / len, star.Py / len, star.Pz / len);
            if (scene.CockpitLocal)
                sun = System.Numerics.Vector3.Transform(sun, System.Numerics.Quaternion.Normalize(new System.Numerics.Quaternion(
                    -scene.CockpitSpinX, -scene.CockpitSpinY, -scene.CockpitSpinZ, scene.CockpitSpinW)));
            push.Count = sun.X;
            push.PixelAngle = sun.Y;
            push.Time = sun.Z;
        }
        // Lampe de cabine : le projecteur du shader sert de lumière intérieure (position
        // relative à la caméra, en km). Chaude, juste au-dessus de la planche.
        push.Cx = 0.0f;
        push.Cy = 0.34f / 1000.0f;
        push.Cz = -0.30f / 1000.0f;
        push.SpinSin = 0.30f;
        cb.PushConstants(
            _sceneLayout,
            VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit,
            0,
            MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref push, 1)));
        var glassStart = Math.Clamp(scene.CockpitGlassStart, 0, indexCount);
        if (glassStart > 0)
            cb.DrawIndexed(glassStart, 1, 0, 0, 0);
        if (glassStart < indexCount)
        {
            cb.BindPipeline(VkPipelineBindPoint.Graphics, _cockpitGlassPipeline);
            cb.DrawIndexed(indexCount - glassStart, 1, glassStart, 0, 0);
        }
    }
}
