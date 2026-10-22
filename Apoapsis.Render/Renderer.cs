using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Brutal;
using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.ImGuiApi.Backends;
using Brutal.Numerics;
using Brutal.ShaderCApi;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;

namespace Apoapsis.Render;

/// <summary>
/// Chaîne de rendu complète écrite dans le style officiel BRUTAL : fenêtre Glfw,
/// instance/device/surface via les enveloppes Brutal.Vulkan (zéro P/Invoke),
/// swapchain + render pass de présentation gérés ici (BRUTAL n'en fournit pas —
/// on suit la structure du VulkanBackend officiel), pipeline de scène compilé au
/// lancement par shaderc, et backends ImGui officiels branchés sur ce render pass.
/// </summary>
public unsafe sealed class Renderer : IDisposable
{
    /// <summary>Images « en vol » : la frame N+1 s'enregistre pendant que la N passe sur le GPU.</summary>
    private const int FramesInFlight = 2;

    // — Fenêtre —
    private readonly GlfwWindow _window;

    // — Vulkan (enveloppes officielles) —
    private Instance _instance = null!;
    private VkSurfaceKHR _surface;
    private PhysicalDevice _physicalDevice = null!;
    private DeviceEx _device = null!;
    private Queue _graphicsQueue = null!;
    private int _queueFamily;

    // — Swapchain + render pass de présentation (code maison, style VulkanBackend) —
    private VkSwapchainKHR _swapchain;
    private VkSurfaceFormatKHR _surfaceFormat;
    private VkExtent2D _extent;
    private VkImage[] _swapImages = [];
    private VkImageView[] _swapViews = [];
    private VkFramebuffer[] _framebuffers = [];
    private VkSemaphore[] _renderFinished = [];
    private VkRenderPass _renderPass;
    private int _minImageCount = 2;

    // — Pipeline de scène (triangle de démo) —
    private VkPipelineLayout _sceneLayout;
    private VkPipeline _scenePipeline;
    private VkShaderModule _vsModule;
    private VkShaderModule _fsModule;

    // — Frames en vol —
    private VkCommandPool _cmdPool;
    private CommandBuffer[] _cmdBuffers = [];
    private VkFence[] _fences = [];
    private VkSemaphore[] _imageAvailable = [];
    private int _frameSlot;

    // — ImGui (contexte + backends officiels) —
    private ImGuiContextPtr _imguiContext;
    private GlfwBackend? _glfwBackend;
    private VulkanBackend? _vulkanBackend;
    private int _backendImageCount;

    private bool _disposed;

    /// <summary>Nom du GPU retenu par le critère « discret + swapchain + file graphique ».</summary>
    public string GpuName { get; private set; } = "";

    /// <summary>Largeur/hauteur courantes de la swapchain (peuvent changer au redimensionnement).</summary>
    public int Width => _extent.Width;
    public int Height => _extent.Height;

    /// <summary>Nombre d'images de la swapchain (2 ou 3 selon le mode de présentation).</summary>
    public int ImageCount => _swapImages.Length;

    /// <summary>La fenêtre a été fermée (croix, Alt+F4…).</summary>
    public bool WindowShouldClose => _window.ShouldClose;

    public Renderer(string title, int width, int height)
    {
        if (!Glfw.Init())
            throw new InvalidOperationException("Glfw : initialisation impossible (pas de display ?)");

        Glfw.WindowHint(GlfwWindowHint.ClientApi, 0); // 0 == GLFW_NO_API : Vulkan crée lui-même la surface
        _window = Glfw.CreateWindow(new GlfwWindow.CreateInfo
        {
            Title = title,
            Size = new int2(width, height),
        });

        if (!Glfw.VulkanSupported())
            throw new InvalidOperationException("Glfw : aucun support Vulkan");

        CreateInstance();
        CreateSurface();
        PickDeviceAndQueue();
        CreateSwapchain();
        CreateRenderPass();
        CreateSwapchainViews();
        CreateSceneShaders();
        CreateScenePipeline();
        CreateFrameResources();
        CreateImGui();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        _device.WaitIdle();

        // ImGui d'abord : ses backends tiennent une référence à la file et au render pass.
        _vulkanBackend?.Dispose();
        _glfwBackend?.Dispose();
        ImGui.DestroyContext(_imguiContext);

        DestroySwapchainViews();
        _device.DestroySwapchainKHR(_swapchain, null);
        _device.DestroyPipeline(_scenePipeline, null);
        _device.DestroyPipelineLayout(_sceneLayout, null);
        _device.DestroyShaderModule(_vsModule, null);
        _device.DestroyShaderModule(_fsModule, null);
        _device.DestroyRenderPass(_renderPass, null);

        for (var i = 0; i < FramesInFlight; i++)
        {
            _device.DestroyFence(_fences[i], null);
            _device.DestroySemaphore(_imageAvailable[i], null);
        }
        _device.DestroyCommandPool(_cmdPool, null);

        _instance.DestroySurfaceKHR(_surface, null);
        _device.Dispose();
        _instance.Dispose();
        _window.Dispose();
        Glfw.Terminate();
    }

    public void RequestClose() => _window.ShouldClose = true;

    public void PollEvents() => Glfw.PollEvents();

    /// <summary>Passe UI : NewFrame des deux backends officiels puis ImGui.NewFrame.</summary>
    public void BeginUiFrame()
    {
        _glfwBackend!.NewFrame();
        _vulkanBackend!.NewFrame();
        ImGui.NewFrame();
    }

    /// <summary>
    /// Clôt la frame UI et la présente : acquisition, enregistrement (fond + triangle + ImGui),
    /// soumission, présentation — avec recréation de swapchain si nécessaire.
    /// </summary>
    public void RenderFrame()
    {
        ImGui.Render();
        var drawData = ImGui.GetDrawData();

        var fb = _window.FramebufferSize;
        if (fb.X == 0 || fb.Y == 0)
            return; // fenêtre réduite : rien à rendre

        if (fb.X != _extent.Width || fb.Y != _extent.Height)
        {
            RecreateSwapchainResources();
            return; // on s'y remet à la frame suivante
        }

        var slot = _frameSlot;
        _device.WaitForFence(_fences[slot], -1);

        var acquire = _device.AcquireNextImageKHR(_swapchain, -1, _imageAvailable[slot], default, out int imageIndex);
        if (acquire == VkResult.ErrorOutOfDateKHR)
        {
            RecreateSwapchainResources();
            return;
        }

        _device.ResetFences([_fences[slot]]);

        var cb = _cmdBuffers[slot];
        cb.Reset();
        cb.Begin(new VkCommandBufferBeginInfo { Flags = VkCommandBufferUsageFlags.OneTimeSubmitBit });

        var clear = new VkClearValue
        {
            Color = new VkClearColorValue { Float32 = new float4(0.015f, 0.015f, 0.04f, 1f) },
        };
        var renderPassInfo = new VkRenderPassBeginInfo
        {
            RenderPass = _renderPass,
            Framebuffer = _framebuffers[imageIndex],
            RenderArea = new VkRect2D { Extent = _extent },
            ClearValueCount = 1,
            ClearValues = &clear,
        };
        cb.BeginRenderPass(in renderPassInfo, VkSubpassContents.Inline);

        cb.BindPipeline(VkPipelineBindPoint.Graphics, _scenePipeline);
        cb.SetViewport(0, [new VkViewport { Width = _extent.Width, Height = _extent.Height, MaxDepth = 1f }]);
        cb.SetScissor(0, [new VkRect2D { Extent = _extent }]);
        cb.Draw(3, 1, 0, 0);

        // ImGui se dessine en dernier dans le render pass : il repasse pipeline,
        // viewport, scissor et descripteurs par les siens.
        _vulkanBackend!.RenderDrawData(drawData, cb);

        cb.EndRenderPass();
        cb.End();

        _graphicsQueue.Submit(
            [_imageAvailable[slot]],
            [VkPipelineStageFlags.ColorAttachmentOutputBit],
            [_cmdBuffers[slot]],
            [_renderFinished[imageIndex]],
            _fences[slot]);

        var waitSemaphore = _renderFinished[imageIndex];
        var swapchain = _swapchain;
        var presentIndex = imageIndex;
        var present = _graphicsQueue.PresentKHR(new VkPresentInfoKHR
        {
            WaitSemaphoreCount = 1,
            WaitSemaphores = &waitSemaphore,
            SwapchainCount = 1,
            Swapchains = &swapchain,
            ImageIndices = &presentIndex,
        });
        if (present is VkResult.ErrorOutOfDateKHR or VkResult.SuboptimalKHR)
            RecreateSwapchainResources();

        _frameSlot = (slot + 1) % FramesInFlight;
    }

    // ------------------------------------------------------------------
    //  Instance / surface / GPU
    // ------------------------------------------------------------------

    private void CreateInstance()
    {
        // Extensions exigées par Glfw : VK_KHR_surface + surface de plateforme.
        var extensions = new HashSet<string>();
        var required = Glfw.GetRequiredInstanceExtensions(out uint count);
        for (var i = 0; i < count; i++)
        {
            var name = Marshal.PtrToStringUTF8((IntPtr)required[i]);
            if (!string.IsNullOrEmpty(name))
                extensions.Add(name);
        }

        // Chaînes UTF-8 terminées par \0, référencées en statique (valables le temps de l'appel).
        var appName = "apoapsis\0"u8;
        var engineName = "brutal\0"u8;
        var pAppName = (byte*)Unsafe.AsPointer(ref MemoryMarshal.GetReference(appName));
        var pEngineName = (byte*)Unsafe.AsPointer(ref MemoryMarshal.GetReference(engineName));

        var appInfo = new VkApplicationInfo
        {
            ApplicationName = pAppName,
            ApplicationVersion = 0,
            EngineName = pEngineName,
            EngineVersion = 0,
            ApiVersion = (int)VulkanHelpers.Api.VERSION_1_3,
        };

        _instance = Vulkan.CreateInstance(new Instance.CreateInfo
        {
            AppInfo = appInfo,
            Flags = VulkanHelpers.GetPlatformRequiredInstanceCreateFlags(),
            EnabledExtensions = extensions,
            EnabledLayers = [],
        });
    }

    private void CreateSurface()
    {
        var result = Glfw.CreateWindowSurface(_instance.VkHandle, _window, out ulong surface);
        if ((VkResult)result != VkResult.Success)
            throw new InvalidOperationException($"Glfw : création de la surface Vulkan impossible (VkResult {result})");
        _surface = new VkSurfaceKHR((nint)surface);
    }

    private void PickDeviceAndQueue()
    {
        PhysicalDevice? chosen = null;
        var chosenScore = -1;
        var chosenFamily = -1;

        foreach (var pd in _instance.PhysicalDevices)
        {
            Console.WriteLine($"[apoapsis] GPU candidat : {pd.GetDeviceName()} ({pd.GetProperties().DeviceType})");
            if (!pd.SupportsExtension(VK.KHR_SWAPCHAIN_EXTENSION_NAME))
                continue;

            var family = pd.FindQueueFamily(VkQueueFlags.GraphicsBit);
            if (family < 0)
                continue;

            if (!pd.GetSurfaceSupportKHR(family, _surface))
                continue;

            // On préfère le GPU discret (carte dédiée) au GPU intégré.
            var score = pd.GetProperties().DeviceType == VkPhysicalDeviceType.DiscreteGpu ? 100 : 0;
            if (score > chosenScore)
            {
                chosen = pd;
                chosenScore = score;
                chosenFamily = family;
            }
        }

        if (chosen is null)
            throw new InvalidOperationException("Vulkan : aucun GPU exploitable (swapchain + file graphique + présentation)");

        _physicalDevice = chosen;
        _queueFamily = chosenFamily;
        GpuName = chosen.GetDeviceName();
        Console.WriteLine($"[apoapsis] GPU retenu : {GpuName} (file graphique {_queueFamily})");

        var deviceExtensions = new HashSet<string> { VK.KHR_SWAPCHAIN_EXTENSION_NAME };
        VulkanHelpers.AddMandatoryIfSupportedDeviceExtensions(deviceExtensions, _physicalDevice);

        var priority = 1.0f;
        _device = _physicalDevice.CreateDevice(new DeviceEx.CreateInfo
        {
            Extensions = deviceExtensions,
            QueueCreateInfos =
            [
                new VkDeviceQueueCreateInfo
                {
                    QueueFamilyIndex = _queueFamily,
                    QueueCount = 1,
                    QueuePriorities = &priority,
                },
            ],
        });
        _graphicsQueue = _device.GetQueue(_queueFamily, 0);
    }

    // ------------------------------------------------------------------
    //  Swapchain + render pass de présentation
    // ------------------------------------------------------------------

    private void CreateSwapchain()
    {
        var caps = _physicalDevice.GetSurfaceCapabilitiesKHR(_surface);
        _surfaceFormat = SelectSurfaceFormat();
        var presentMode = SelectPresentMode();

        // Étendue : celle imposée par la surface, sinon celle de la fenêtre bornée aux caps.
        if (caps.CurrentExtent.Width != -1)
        {
            _extent = caps.CurrentExtent;
        }
        else
        {
            var fb = _window.FramebufferSize;
            _extent = new VkExtent2D
            {
                Width = Math.Clamp(fb.X, caps.MinImageExtent.Width, caps.MaxImageExtent.Width),
                Height = Math.Clamp(fb.Y, caps.MinImageExtent.Height, caps.MaxImageExtent.Height),
            };
        }

        // MAILBOX → 3 images (triple buffering), sinon 2 ; toujours ≥ 2 pour ImGui
        // et toujours dans les bornes de la surface.
        var imageCount = presentMode == VkPresentModeKHR.MailboxKHR ? 3 : 2;
        imageCount = Math.Max(imageCount, caps.MinImageCount);
        imageCount = Math.Max(imageCount, 2);
        if (caps.MaxImageCount != 0)
            imageCount = Math.Min(imageCount, caps.MaxImageCount);

        // Le backend ImGui exige 2 ≤ MinImageCount ≤ ImageCount.
        _minImageCount = Math.Clamp(caps.MinImageCount, 2, imageCount);

        var oldSwapchain = _swapchain;
        _swapchain = _device.CreateSwapchainKHR(
            new VkSwapchainCreateInfoKHR
            {
                Surface = _surface,
                MinImageCount = imageCount,
                ImageFormat = _surfaceFormat.Format,
                ImageColorSpace = _surfaceFormat.ColorSpace,
                ImageExtent = _extent,
                ImageArrayLayers = 1,
                ImageUsage = VkImageUsageFlags.ColorAttachmentBit,
                ImageSharingMode = VkSharingMode.Exclusive,
                PreTransform = caps.SupportedTransforms.HasFlag(VkSurfaceTransformFlagsKHR.IdentityBitKHR)
                    ? VkSurfaceTransformFlagsKHR.IdentityBitKHR
                    : caps.CurrentTransform,
                CompositeAlpha = VkCompositeAlphaFlagsKHR.OpaqueBitKHR,
                PresentMode = presentMode,
                Clipped = true,
                OldSwapchain = oldSwapchain,
            },
            null);
        if (oldSwapchain.IsNotNull())
            _device.DestroySwapchainKHR(oldSwapchain, null);

        var count = _device.GetSwapchainImagesKHR_Count(_swapchain);
        _swapImages = new VkImage[count];
        _device.GetSwapchainImagesKHR_Write(_swapchain, _swapImages);
        Console.WriteLine($"[apoapsis] swapchain : {_surfaceFormat.Format} {_surfaceFormat.ColorSpace}, {presentMode}, {_extent.Width}x{_extent.Height}, {count} images");
    }

    private VkSurfaceFormatKHR SelectSurfaceFormat()
    {
        // UNORM de préférence (et non SRGB) : les couleurs ImGui sont déjà encodées
        // en sRGB, un format SRGB les éclaircirait une seconde fois.
        ReadOnlySpan<VkFormat> requested = [VkFormat.B8G8R8A8UNorm, VkFormat.R8G8B8A8UNorm];

        var count = _physicalDevice.GetSurfaceFormatsKHR_Count(_surface);
        var formats = new VkSurfaceFormatKHR[count];
        _physicalDevice.GetSurfaceFormatsKHR_Write(_surface, formats);

        // Un seul format Undefined signifie « tous les formats sont acceptés ».
        if (formats.Length == 1 && formats[0].Format == VkFormat.Undefined)
            return new VkSurfaceFormatKHR { Format = VkFormat.B8G8R8A8UNorm, ColorSpace = VkColorSpaceKHR.SRGBNonlinearKHR };

        foreach (var wanted in requested)
            foreach (var available in formats)
                if (available.Format == wanted && available.ColorSpace == VkColorSpaceKHR.SRGBNonlinearKHR)
                    return available;

        return formats[0];
    }

    private VkPresentModeKHR SelectPresentMode()
    {
        var count = _physicalDevice.GetSurfacePresentModesKHR_Count(_surface);
        var modes = new VkPresentModeKHR[count];
        _physicalDevice.GetSurfacePresentModesKHR_Write(_surface, modes);

        foreach (var mode in modes)
            if (mode == VkPresentModeKHR.MailboxKHR)
                return mode;

        return VkPresentModeKHR.FifoKHR; // toujours garanti par la spec
    }

    private void CreateRenderPass()
    {
        var attachment = new VkAttachmentDescription
        {
            Format = _surfaceFormat.Format,
            Samples = VkSampleCountFlags._1Bit,
            LoadOp = VkAttachmentLoadOp.Clear,
            StoreOp = VkAttachmentStoreOp.Store,
            StencilLoadOp = VkAttachmentLoadOp.DontCare,
            StencilStoreOp = VkAttachmentStoreOp.DontCare,
            InitialLayout = VkImageLayout.Undefined,
            FinalLayout = VkImageLayout.PresentSrcKHR,
        };
        var colorReference = new VkAttachmentReference
        {
            Attachment = 0,
            Layout = VkImageLayout.ColorAttachmentOptimal,
        };
        var subpass = new VkSubpassDescription
        {
            PipelineBindPoint = VkPipelineBindPoint.Graphics,
            ColorAttachmentCount = 1,
            ColorAttachments = &colorReference,
        };
        var dependency = new VkSubpassDependency
        {
            SrcSubpass = VK.SUBPASS_EXTERNAL,
            DstSubpass = 0,
            SrcStageMask = VkPipelineStageFlags.ColorAttachmentOutputBit,
            DstStageMask = VkPipelineStageFlags.ColorAttachmentOutputBit,
            SrcAccessMask = VkAccessFlags.None,
            DstAccessMask = VkAccessFlags.ColorAttachmentWriteBit,
        };

        _renderPass = _device.CreateRenderPass(
            new VkRenderPassCreateInfo
            {
                AttachmentCount = 1,
                Attachments = &attachment,
                SubpassCount = 1,
                Subpasses = &subpass,
                DependencyCount = 1,
                Dependencies = &dependency,
            },
            null);
    }

    private void CreateSwapchainViews()
    {
        _swapViews = new VkImageView[_swapImages.Length];
        _framebuffers = new VkFramebuffer[_swapImages.Length];
        _renderFinished = new VkSemaphore[_swapImages.Length];

        for (var i = 0; i < _swapImages.Length; i++)
        {
            _swapViews[i] = _device.CreateImageView(
                new VkImageViewCreateInfo
                {
                    Image = _swapImages[i],
                    ViewType = VkImageViewType._2D,
                    Format = _surfaceFormat.Format,
                    SubresourceRange = new VkImageSubresourceRange
                    {
                        AspectMask = VkImageAspectFlags.ColorBit,
                        LevelCount = 1,
                        LayerCount = 1,
                    },
                },
                null);

            var attachment = _swapViews[i];
            _framebuffers[i] = _device.CreateFramebuffer(
                new VkFramebufferCreateInfo
                {
                    RenderPass = _renderPass,
                    AttachmentCount = 1,
                    Attachments = &attachment,
                    Width = _extent.Width,
                    Height = _extent.Height,
                    Layers = 1,
                },
                null);

            // Un sémaphore de présentation par image de swapchain (réutilisé entre frames).
            _renderFinished[i] = _device.CreateSemaphore(new VkSemaphoreCreateInfo(), null);
        }
    }

    private void DestroySwapchainViews()
    {
        for (var i = 0; i < _framebuffers.Length; i++)
        {
            _device.DestroyFramebuffer(_framebuffers[i], null);
            _device.DestroyImageView(_swapViews[i], null);
        }
        for (var i = 0; i < _renderFinished.Length; i++)
            _device.DestroySemaphore(_renderFinished[i], null);

        _swapViews = [];
        _framebuffers = [];
        _renderFinished = [];
    }

    private void RecreateSwapchainResources()
    {
        var fb = _window.FramebufferSize;
        if (fb.X == 0 || fb.Y == 0)
            return; // fenêtre réduite : on réessaiera plus tard

        _device.WaitIdle();

        // Vues/framebuffers/semaphores dépendent des images : à détruire avant la swapchain.
        DestroySwapchainViews();

        var oldFormat = _surfaceFormat.Format;
        CreateSwapchain();

        // Un changement de format de surface invalide le render pass (et le pipeline qui le référence).
        if (_surfaceFormat.Format != oldFormat)
        {
            _device.DestroyPipeline(_scenePipeline, null);
            _device.DestroyRenderPass(_renderPass, null);
            CreateRenderPass();
            CreateScenePipeline();
        }

        CreateSwapchainViews();

        // La taille du swapchain est figée dans le backend ImGui dès la 2ᵉ frame :
        // si le nombre d'images a changé, on reconstruit le backend.
        if (_swapImages.Length != _backendImageCount)
        {
            _backendImageCount = _swapImages.Length;
            RecreateImGuiBackend();
        }
    }

    // ------------------------------------------------------------------
    //  Shaders + pipeline de scène
    // ------------------------------------------------------------------

    private void CreateSceneShaders()
    {
        var baseDir = AppContext.BaseDirectory;
        var vsSpirV = ShaderCompiler.CompileToSpirV(Path.Combine(baseDir, "shaders", "triangle.vert"), ShaderKind.VertexShader);
        var fsSpirV = ShaderCompiler.CompileToSpirV(Path.Combine(baseDir, "shaders", "triangle.frag"), ShaderKind.FragmentShader);

        fixed (byte* pVs = vsSpirV)
        fixed (byte* pFs = fsSpirV)
        {
            var vsInfo = new VkShaderModuleCreateInfo { CodeSize = (ByteSize64)(ulong)vsSpirV.Length, Code = (int*)pVs };
            var fsInfo = new VkShaderModuleCreateInfo { CodeSize = (ByteSize64)(ulong)fsSpirV.Length, Code = (int*)pFs };
            _vsModule = _device.CreateShaderModule(in vsInfo, null);
            _fsModule = _device.CreateShaderModule(in fsInfo, null);
        }
    }

    private void CreateScenePipeline()
    {
        var main = "main\0"u8;
        var pMain = (byte*)Unsafe.AsPointer(ref MemoryMarshal.GetReference(main));

        VkPipelineShaderStageCreateInfo* stages = stackalloc VkPipelineShaderStageCreateInfo[2];
        stages[0] = new VkPipelineShaderStageCreateInfo { Stage = VkShaderStageFlags.VertexBit, Module = _vsModule, Name = pMain };
        stages[1] = new VkPipelineShaderStageCreateInfo { Stage = VkShaderStageFlags.FragmentBit, Module = _fsModule, Name = pMain };

        _sceneLayout = _device.CreatePipelineLayout([], [], null);

        var vertexInput = new VkPipelineVertexInputStateCreateInfo();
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

        _scenePipeline = _device.CreateGraphicsPipeline(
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
                DepthStencilState = null, // pas d'attachement de profondeur dans le render pass
                ColorBlendState = &colorBlend,
                DynamicState = &dynamicState,
                Layout = _sceneLayout,
                RenderPass = _renderPass,
                Subpass = 0,
                BasePipelineIndex = -1,
            },
            null);
    }

    // ------------------------------------------------------------------
    //  Frames en vol
    // ------------------------------------------------------------------

    private void CreateFrameResources()
    {
        _cmdPool = _device.CreateCommandPool(
            new VkCommandPoolCreateInfo
            {
                Flags = VkCommandPoolCreateFlags.ResetCommandBufferBit,
                QueueFamilyIndex = _queueFamily,
            },
            null);

        _cmdBuffers = new CommandBuffer[FramesInFlight];
        _fences = new VkFence[FramesInFlight];
        _imageAvailable = new VkSemaphore[FramesInFlight];

        for (var i = 0; i < FramesInFlight; i++)
        {
            _cmdBuffers[i] = _device.AllocateCommandBuffer(
                new VkCommandBufferAllocateInfo
                {
                    CommandPool = _cmdPool,
                    Level = VkCommandBufferLevel.Primary,
                });
            _fences[i] = _device.CreateFence(new VkFenceCreateInfo { Flags = VkFenceCreateFlags.SignaledBit }, null);
            _imageAvailable[i] = _device.CreateSemaphore(new VkSemaphoreCreateInfo(), null);
        }
    }

    // ------------------------------------------------------------------
    //  ImGui (contexte + backends officiels)
    // ------------------------------------------------------------------

    private void CreateImGui()
    {
        _imguiContext = ImGui.CreateContext();

        var io = ImGui.GetIO();
        io.ConfigFlags |= ImGuiConfigFlags.DockingEnable;
        ImGui.StyleColorsDark();

        // Ordre imposé par les backends : plateforme d'abord (elle enregistre le
        // hook de surface Vulkan utilisé par le backend de rendu).
        _glfwBackend = new GlfwBackend(_window, GlfwBackend.ClientApi.Vulkan);
        _backendImageCount = _swapImages.Length;
        CreateImGuiRendererBackend();
    }

    private void CreateImGuiRendererBackend()
    {
        _vulkanBackend = new VulkanBackend(new VulkanBackend.CreateInfo
        {
            Device = _device,
            GraphicsQueue = _graphicsQueue,
            RenderPass = _renderPass,
            SubPass = 0,
            MinImageCount = _minImageCount, // toujours 2 ≤ MinImageCount ≤ ImageCount
            ImageCount = _backendImageCount,
            SampleCount = VkSampleCountFlags._1Bit,
            DescriptorPoolSize = 64,
        });
    }

    private void RecreateImGuiBackend()
    {
        _vulkanBackend?.Dispose();
        _vulkanBackend = null;
        CreateImGuiRendererBackend();
    }
}
