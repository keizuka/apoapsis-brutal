using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Brutal;
using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.ImGuiApi.Backends;
using Brutal.Numerics;
using Brutal.Pointers;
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
public unsafe sealed partial class Renderer : IDisposable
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
    private VkImage _depthImage;
    private VkDeviceMemory _depthMemory;
    private VkImageView _depthView;
    private bool _depthReady;
    private int _minImageCount = 2;

    // — Pipeline de scène (raytracer plein écran) + lignes d'orbite —
    private VkPipelineLayout _sceneLayout;
    private VkPipeline _scenePipeline;
    private VkPipeline _linesPipeline;
    private VkPipeline _linesDepthPipeline;
    private VkShaderModule _vsModule;
    private VkShaderModule _fsModule;
    private VkShaderModule _linesVsModule;
    private VkShaderModule _linesFsModule;
    private VkPipeline _terrainPipeline;
    private VkShaderModule _terrainVsModule;
    private VkShaderModule _terrainFsModule;

    // — Storage buffer de corps (un par frame en vol, écriture host-visible) —
    private DescriptorSetLayoutEx _bodiesSetLayout = null!;
    private DescriptorPoolEx _bodiesPool = null!;
    private readonly VkBuffer[] _bodiesBuffers = new VkBuffer[FramesInFlight];
    private readonly VkDeviceMemory[] _bodiesMemory = new VkDeviceMemory[FramesInFlight];
    private readonly Ptr<SceneBody>[] _bodiesMapped = new Ptr<SceneBody>[FramesInFlight];
    private readonly VkDescriptorSet[] _bodiesSets = new VkDescriptorSet[FramesInFlight];

    // — Vertex buffer de lignes (un par frame en vol) —
    private readonly VkBuffer[] _linesBuffers = new VkBuffer[FramesInFlight];
    private readonly VkDeviceMemory[] _linesMemory = new VkDeviceMemory[FramesInFlight];
    private readonly Ptr<LineVertex>[] _linesMapped = new Ptr<LineVertex>[FramesInFlight];

    // — Scène de la frame courante (remplie par le jeu via SetScene) —
    private SceneView? _scene;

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

    /// <summary>Le GPU retenu est intégré au processeur (pas de carte dédiée) : réglages plus légers par défaut.</summary>
    public bool IntegratedGpu { get; private set; }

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
        CreateDepthResources();
        CreateSwapchainViews();
        CreateScaleResources();
        CreateFrameResources();
        CreateBodiesResources();
        CreateTextureResources();
        CreateTerrainArena();
        CreateSceneShaders();
        CreateMeshResources();
        CreatePipelineLayout();
        CreatePipelines();
        CreateLineBuffers();
        CreateImGui();
        CreateCanvasUi();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        _device.WaitIdle();
        DestroyTimestamps();

        // ImGui d'abord : ses backends tiennent une référence à la file et au render pass.
        DestroyUiImages();
        DestroyCanvasUi();
        _vulkanBackend?.Dispose();
        _glfwBackend?.Dispose();
        ImGui.DestroyContext(_imguiContext);

        DestroyScaleResources();
        if (_uiPassReady)
            _device.DestroyRenderPass(_uiPass, null);
        DestroySwapchainViews();
        DestroyDepthResources();
        _device.DestroySwapchainKHR(_swapchain, null);
        DestroyPipelines();
        _device.DestroyPipelineLayout(_sceneLayout, null);
        _device.DestroyShaderModule(_vsModule, null);
        _device.DestroyShaderModule(_fsModule, null);
        _device.DestroyShaderModule(_linesVsModule, null);
        _device.DestroyShaderModule(_linesFsModule, null);
        _device.DestroyShaderModule(_terrainVsModule, null);
        _device.DestroyShaderModule(_terrainFsModule, null);
        for (var i = 0; i < FramesInFlight; i++)
        {
            _device.DestroyBuffer(_bodiesBuffers[i], null);
            _device.FreeMemory(_bodiesMemory[i], null);
            _device.DestroyBuffer(_linesBuffers[i], null);
            _device.FreeMemory(_linesMemory[i], null);
        }
        DestroyTerrainResources();
        DestroyMeshResources();
        _bodiesPool.Dispose();
        _bodiesSetLayout.Dispose();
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

    /// <summary>Fenêtre Glfw (saisie souris/clavier pour les contrôles caméra du jeu).</summary>
    public GlfwWindow Window => _window;

    /// <summary>
    /// Donne la scène à rendre à la prochaine <see cref="RenderFrame"/> :
    /// corps (storage buffer), lignes d'orbite, vaisseau, base caméra.
    /// </summary>
    public void SetScene(SceneView? scene) => _scene = scene;

    /// <summary>
    /// Passe UI : NewFrame des deux backends officiels puis ImGui.NewFrame.
    /// <paramref name="mouseOverride"/> remplace la position de la souris vue par
    /// ImGui (curseur projeté sur la planche du cockpit → coordonnées de la toile).
    /// </summary>
    public void BeginUiFrame(float2? mouseOverride = null)
    {
        _glfwBackend!.NewFrame();
        _vulkanBackend!.NewFrame();
        if (mouseOverride is { } mouse)
            ImGui.GetIO().AddMousePosEvent(mouse.X, mouse.Y);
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

        ApplySceneResources(_scene);

        if (fb.X != _extent.Width || fb.Y != _extent.Height)
        {
            RecreateSwapchainResources();
            return; // on s'y remet à la frame suivante
        }

        var slot = _frameSlot;
        _device.WaitForFence(_fences[slot], -1);
        ReadTimestamps(slot);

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
        BeginTimestamps(cb, slot);

        // Toile du cockpit d'abord (hors écran) : les écrans de la planche de bord ;
        // puis les données de la frame et la carte d'ombre vue du Soleil.
        RenderCanvas(cb);
        UploadFrame(slot);
        // Pas de repère d'ombre cette image (ombres coupées) : la passe ne sert à rien.
        if (_scene is null || (_scene.ShadowExtent > 0f && !_scene.ShadowReuse))
            RecordShadow(cb, slot);

        VkClearValue* clears = stackalloc VkClearValue[2];
        clears[0].Color = new VkClearColorValue { Float32 = new float4(0.015f, 0.015f, 0.04f, 1f) };
        clears[1].DepthStencil = new VkClearDepthStencilValue { Depth = 0f, Stencil = 0 }; // profondeur inversée : 0 = infini
        RefreshScaleResources();
        var scaled = Scaled;
        _passExtent = scaled ? _scaledExtent : _extent;
        var renderPassInfo = new VkRenderPassBeginInfo
        {
            RenderPass = _renderPass,
            Framebuffer = scaled ? _scaledFramebuffer : _framebuffers[imageIndex],
            RenderArea = new VkRect2D { Extent = _passExtent },
            ClearValueCount = 2,
            ClearValues = clears,
        };
        cb.BeginRenderPass(in renderPassInfo, VkSubpassContents.Inline);

        cb.BindPipeline(VkPipelineBindPoint.Graphics, _scenePipeline);
        cb.SetViewport(0, [new VkViewport { Width = _passExtent.Width, Height = _passExtent.Height, MaxDepth = 1f }]);
        cb.SetScissor(0, [new VkRect2D { Extent = _passExtent }]);
        RecordScene(cb, slot);
        RecordTerrain(cb);
        RecordMesh(cb, slot);
        RecordCockpit(cb, slot);
        RecordOrbitLines(cb, slot);

        if (scaled)
        {
            // Rendu réduit : agrandi sur l'écran, puis l'interface à pleine résolution.
            cb.EndRenderPass();
            RecordUpscale(cb, imageIndex);
            cb.BeginRenderPass(new VkRenderPassBeginInfo
            {
                RenderPass = _uiPass,
                Framebuffer = _framebuffers[imageIndex],
                RenderArea = new VkRect2D { Extent = _extent },
                ClearValueCount = 2,
                ClearValues = clears,
            }, VkSubpassContents.Inline);
        }

        // ImGui se dessine en dernier dans le render pass : il repasse pipeline,
        // viewport, scissor et descripteurs par les siens.
        _vulkanBackend!.RenderDrawData(drawData, cb);

        cb.EndRenderPass();
        var capture = RecordCapture(cb, imageIndex);
        EndTimestamps(cb, slot);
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
        if (capture is { } target)
            FinishCapture(target, slot);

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
        IntegratedGpu = chosen.GetProperties().DeviceType == VkPhysicalDeviceType.IntegratedGpu;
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
        _swapCanBlit = caps.SupportedUsageFlags.HasFlag(VkImageUsageFlags.TransferDstBit);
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
                // TransferSrc : la capture PNG (RequestCapture) copie l'image rendue.
                // TransferDst : le rendu réduit agrandit son image sur celle de l'écran.
                ImageUsage = VkImageUsageFlags.ColorAttachmentBit
                    | (caps.SupportedUsageFlags.HasFlag(VkImageUsageFlags.TransferSrcBit) ? VkImageUsageFlags.TransferSrcBit : 0)
                    | (caps.SupportedUsageFlags.HasFlag(VkImageUsageFlags.TransferDstBit) ? VkImageUsageFlags.TransferDstBit : 0),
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
            FinalLayout = VkImageLayout.PresentSrcKHR,
        };
        // Profondeur : le raytracer remplit tout l'écran, le terrain a besoin d'un
        // tampon pour s'occulter lui-même (et être caché par les corps proches).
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

        var colorReference = new VkAttachmentReference
        {
            Attachment = 0,
            Layout = VkImageLayout.ColorAttachmentOptimal,
        };
        var depthReference = new VkAttachmentReference
        {
            Attachment = 1,
            Layout = VkImageLayout.DepthStencilAttachmentOptimal,
        };
        var subpass = new VkSubpassDescription
        {
            PipelineBindPoint = VkPipelineBindPoint.Graphics,
            ColorAttachmentCount = 1,
            ColorAttachments = &colorReference,
            DepthStencilAttachment = &depthReference,
        };
        var dependency = new VkSubpassDependency
        {
            SrcSubpass = VK.SUBPASS_EXTERNAL,
            DstSubpass = 0,
            SrcStageMask = VkPipelineStageFlags.ColorAttachmentOutputBit | VkPipelineStageFlags.EarlyFragmentTestsBit,
            DstStageMask = VkPipelineStageFlags.ColorAttachmentOutputBit | VkPipelineStageFlags.EarlyFragmentTestsBit,
            SrcAccessMask = VkAccessFlags.None,
            DstAccessMask = VkAccessFlags.ColorAttachmentWriteBit | VkAccessFlags.DepthStencilAttachmentWriteBit,
        };

        _renderPass = _device.CreateRenderPass(
            new VkRenderPassCreateInfo
            {
                AttachmentCount = 2,
                Attachments = attachments,
                SubpassCount = 1,
                Subpasses = &subpass,
                DependencyCount = 1,
                Dependencies = &dependency,
            },
            null);
    }

    // ------------------------------------------------------------------
    //  Tampon de profondeur (recréé avec la swapchain)
    // ------------------------------------------------------------------

    private void CreateDepthResources()
    {
        _depthImage = _device.CreateImage(
            new VkImageCreateInfo
            {
                ImageType = VkImageType._2D,
                Format = VkFormat.D32SFloat,
                Extent = new VkExtent3D { Width = _extent.Width, Height = _extent.Height, Depth = 1 },
                MipLevels = 1,
                ArrayLayers = 1,
                Samples = VkSampleCountFlags._1Bit,
                Tiling = VkImageTiling.Optimal,
                Usage = VkImageUsageFlags.DepthStencilAttachmentBit,
                SharingMode = VkSharingMode.Exclusive,
                InitialLayout = VkImageLayout.Undefined,
            },
            null);

        var requirements = _device.GetImageMemoryRequirements(_depthImage);
        _depthMemory = _device.AllocateMemory(
            new VkMemoryAllocateInfo
            {
                AllocationSize = requirements.Size,
                MemoryTypeIndex = _physicalDevice.FindMemoryType(requirements.MemoryTypeBits, VkMemoryPropertyFlags.DeviceLocalBit),
            },
            null);
        _device.BindImageMemory(_depthImage, _depthMemory, ByteSize.Zero);

        _depthView = _device.CreateImageView(
            new VkImageViewCreateInfo
            {
                Image = _depthImage,
                ViewType = VkImageViewType._2D,
                Format = VkFormat.D32SFloat,
                SubresourceRange = new VkImageSubresourceRange
                {
                    AspectMask = VkImageAspectFlags.DepthBit,
                    LevelCount = 1,
                    LayerCount = 1,
                },
            },
            null);
        _depthReady = true;
    }

    private void DestroyDepthResources()
    {
        if (!_depthReady)
            return;
        _device.DestroyImageView(_depthView, null);
        _device.DestroyImage(_depthImage, null);
        _device.FreeMemory(_depthMemory, null);
        _depthReady = false;
    }

    private void CreateSwapchainViews()
    {
        _swapViews = new VkImageView[_swapImages.Length];
        _framebuffers = new VkFramebuffer[_swapImages.Length];
        _renderFinished = new VkSemaphore[_swapImages.Length];

        VkImageView* attachments = stackalloc VkImageView[2];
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

            attachments[0] = _swapViews[i];
            attachments[1] = _depthView;
            _framebuffers[i] = _device.CreateFramebuffer(
                new VkFramebufferCreateInfo
                {
                    RenderPass = _renderPass,
                    AttachmentCount = 2,
                    Attachments = attachments,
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
        DestroyScaleResources();
        DestroySwapchainViews();
        DestroyDepthResources();

        var oldFormat = _surfaceFormat.Format;
        CreateSwapchain();
        CreateDepthResources();

        // Un changement de format de surface invalide le render pass (et le pipeline qui le référence).
        if (_surfaceFormat.Format != oldFormat)
        {
            DestroyPipelines();
            _device.DestroyRenderPass(_renderPass, null);
            CreateRenderPass();
            CreatePipelines();
            _device.DestroyRenderPass(_uiPass, null);
            _uiPassReady = false;
        }

        CreateSwapchainViews();
        CreateScaleResources();

        // La taille du swapchain est figée dans le backend ImGui dès la 2ᵉ frame :
        // si le nombre d'images a changé, on reconstruit le backend.
        if (BackendImageCount != _backendImageCount)
        {
            _backendImageCount = BackendImageCount;
            RecreateImGuiBackend();
        }
    }

    // ------------------------------------------------------------------
    //  Shaders + pipeline de scène
    // ------------------------------------------------------------------

    private void CreateSceneShaders()
    {
        var baseDir = AppContext.BaseDirectory;
        var vsSpirV = ShaderCompiler.CompileToSpirV(Path.Combine(baseDir, "shaders", "scene.vert"), ShaderKind.VertexShader);
        var fsSpirV = ShaderCompiler.CompileToSpirV(Path.Combine(baseDir, "shaders", "scene.frag"), ShaderKind.FragmentShader);
        var linesVsSpirV = ShaderCompiler.CompileToSpirV(Path.Combine(baseDir, "shaders", "lines.vert"), ShaderKind.VertexShader);
        var linesFsSpirV = ShaderCompiler.CompileToSpirV(Path.Combine(baseDir, "shaders", "lines.frag"), ShaderKind.FragmentShader);
        var terrainVsSpirV = ShaderCompiler.CompileToSpirV(Path.Combine(baseDir, "shaders", "terrain.vert"), ShaderKind.VertexShader);
        var terrainFsSpirV = ShaderCompiler.CompileToSpirV(Path.Combine(baseDir, "shaders", "terrain.frag"), ShaderKind.FragmentShader);

        fixed (byte* pVs = vsSpirV)
        fixed (byte* pFs = fsSpirV)
        fixed (byte* pLinesVs = linesVsSpirV)
        fixed (byte* pLinesFs = linesFsSpirV)
        fixed (byte* pTerrainVs = terrainVsSpirV)
        fixed (byte* pTerrainFs = terrainFsSpirV)
        {
            var vsInfo = new VkShaderModuleCreateInfo { CodeSize = (ByteSize64)(ulong)vsSpirV.Length, Code = (int*)pVs };
            var fsInfo = new VkShaderModuleCreateInfo { CodeSize = (ByteSize64)(ulong)fsSpirV.Length, Code = (int*)pFs };
            var linesVsInfo = new VkShaderModuleCreateInfo { CodeSize = (ByteSize64)(ulong)linesVsSpirV.Length, Code = (int*)pLinesVs };
            var linesFsInfo = new VkShaderModuleCreateInfo { CodeSize = (ByteSize64)(ulong)linesFsSpirV.Length, Code = (int*)pLinesFs };
            var terrainVsInfo = new VkShaderModuleCreateInfo { CodeSize = (ByteSize64)(ulong)terrainVsSpirV.Length, Code = (int*)pTerrainVs };
            var terrainFsInfo = new VkShaderModuleCreateInfo { CodeSize = (ByteSize64)(ulong)terrainFsSpirV.Length, Code = (int*)pTerrainFs };
            _vsModule = _device.CreateShaderModule(in vsInfo, null);
            _fsModule = _device.CreateShaderModule(in fsInfo, null);
            _linesVsModule = _device.CreateShaderModule(in linesVsInfo, null);
            _linesFsModule = _device.CreateShaderModule(in linesFsInfo, null);
            _terrainVsModule = _device.CreateShaderModule(in terrainVsInfo, null);
            _terrainFsModule = _device.CreateShaderModule(in terrainFsInfo, null);
        }
    }

    /// <summary>
    /// Layout commun aux trois pipelines : set 0 = storage buffer de corps, set 1 =
    /// textures des corps ; push constants = base caméra (64 o) + tronçon de
    /// terrain (64 o, ignoré par la scène et les lignes).
    /// </summary>
    private void CreatePipelineLayout()
    {
        _sceneLayout = _device.CreatePipelineLayout(
            [_bodiesSetLayout, _textureSetLayout],
            [new VkPushConstantRange { StageFlags = VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit, Size = (ByteSize32)PushSize }],
            null);
    }

    private void CreatePipelines()
    {
        CreateScenePipeline();
        CreateLinesPipeline();
        CreateTerrainPipeline();
        CreateMeshPipeline();
        CreateShadowPipeline();
        _cockpitPipeline = CreateCockpitPipeline(glass: false);
        _cockpitGlassPipeline = CreateCockpitPipeline(glass: true);
    }

    private void DestroyPipelines()
    {
        _device.DestroyPipeline(_scenePipeline, null);
        _device.DestroyPipeline(_linesPipeline, null);
        _device.DestroyPipeline(_linesDepthPipeline, null);
        _device.DestroyPipeline(_terrainPipeline, null);
        _device.DestroyPipeline(_meshPipeline, null);
        _device.DestroyPipeline(_meshBlendPipeline, null);
        _device.DestroyPipeline(_shadowPipeline, null);
        _device.DestroyPipeline(_terrainShadowPipeline, null);
        _device.DestroyPipeline(_farTerrainShadowPipeline, null);
        _device.DestroyPipeline(_cockpitPipeline, null);
        _device.DestroyPipeline(_cockpitGlassPipeline, null);
    }

    private void CreateScenePipeline()
    {
        var main = "main\0"u8;
        var pMain = (byte*)Unsafe.AsPointer(ref MemoryMarshal.GetReference(main));

        VkPipelineShaderStageCreateInfo* stages = stackalloc VkPipelineShaderStageCreateInfo[2];
        stages[0] = new VkPipelineShaderStageCreateInfo { Stage = VkShaderStageFlags.VertexBit, Module = _vsModule, Name = pMain };
        stages[1] = new VkPipelineShaderStageCreateInfo { Stage = VkShaderStageFlags.FragmentBit, Module = _fsModule, Name = pMain };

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
        // Le triangle plein écran ignore la profondeur (il la remplit pour le terrain
        // via la couleur ; le terrain teste contre ce qu'il écrit lui-même).
        var noDepth = new VkPipelineDepthStencilStateCreateInfo
        {
            DepthTestEnable = false,
            DepthWriteEnable = false,
            DepthCompareOp = VkCompareOp.Always,
            StencilTestEnable = false,
        };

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
                DepthStencilState = &noDepth,
                ColorBlendState = &colorBlend,
                DynamicState = &dynamicState,
                Layout = _sceneLayout,
                RenderPass = _renderPass,
                Subpass = 0,
                BasePipelineIndex = -1,
            },
            null);
    }

    private void CreateLinesPipeline()
    {
        var main = "main\0"u8;
        var pMain = (byte*)Unsafe.AsPointer(ref MemoryMarshal.GetReference(main));

        VkPipelineShaderStageCreateInfo* stages = stackalloc VkPipelineShaderStageCreateInfo[2];
        stages[0] = new VkPipelineShaderStageCreateInfo { Stage = VkShaderStageFlags.VertexBit, Module = _linesVsModule, Name = pMain };
        stages[1] = new VkPipelineShaderStageCreateInfo { Stage = VkShaderStageFlags.FragmentBit, Module = _linesFsModule, Name = pMain };

        // Un sommet = xyz float + RGBA8 (16 o) ; le format Unorm déballe la couleur en float4.
        VkVertexInputBindingDescription binding = new()
        {
            Binding = 0,
            Stride = (ByteSize32)LineVertex.Stride,
            InputRate = VkVertexInputRate.Vertex,
        };
        VkVertexInputAttributeDescription* attributes = stackalloc VkVertexInputAttributeDescription[2];
        attributes[0] = new VkVertexInputAttributeDescription { Location = 0, Binding = 0, Format = VkFormat.R32G32B32SFloat, Offset = (ByteSize32)0 };
        attributes[1] = new VkVertexInputAttributeDescription { Location = 1, Binding = 0, Format = VkFormat.R8G8B8A8UNorm, Offset = (ByteSize32)12 };
        var vertexInput = new VkPipelineVertexInputStateCreateInfo
        {
            VertexBindingDescriptionCount = 1,
            VertexBindingDescriptions = &binding,
            VertexAttributeDescriptionCount = 2,
            VertexAttributeDescriptions = attributes,
        };
        var inputAssembly = new VkPipelineInputAssemblyStateCreateInfo { Topology = VkPrimitiveTopology.LineList };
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
        var noDepth = new VkPipelineDepthStencilStateCreateInfo
        {
            DepthTestEnable = false,
            DepthWriteEnable = false,
            DepthCompareOp = VkCompareOp.Always,
            StencilTestEnable = false,
        };

        _linesPipeline = _device.CreateGraphicsPipeline(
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
                DepthStencilState = &noDepth,
                ColorBlendState = &colorBlend,
                DynamicState = &dynamicState,
                Layout = _sceneLayout,
                RenderPass = _renderPass,
                Subpass = 0,
                BasePipelineIndex = -1,
            },
            null);

        // Variante testée contre la profondeur des maillages (sans l'écrire) : tracés d'une
        // salle (écrans, moniteurs) cachés par ce qui est devant eux.
        var testDepth = new VkPipelineDepthStencilStateCreateInfo
        {
            DepthTestEnable = true,
            DepthWriteEnable = false,
            DepthCompareOp = VkCompareOp.GreaterOrEqual, // profondeur inversée
            StencilTestEnable = false,
        };
        _linesDepthPipeline = _device.CreateGraphicsPipeline(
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
                DepthStencilState = &testDepth,
                ColorBlendState = &colorBlend,
                DynamicState = &dynamicState,
                Layout = _sceneLayout,
                RenderPass = _renderPass,
                Subpass = 0,
                BasePipelineIndex = -1,
            },
            null);
    }

    /// <summary>Pipeline du terrain : tronçons voxel opaques, test et écriture de profondeur.</summary>
    private void CreateTerrainPipeline()
    {
        var main = "main\0"u8;
        var pMain = (byte*)Unsafe.AsPointer(ref MemoryMarshal.GetReference(main));

        VkPipelineShaderStageCreateInfo* stages = stackalloc VkPipelineShaderStageCreateInfo[2];
        stages[0] = new VkPipelineShaderStageCreateInfo { Stage = VkShaderStageFlags.VertexBit, Module = _terrainVsModule, Name = pMain };
        stages[1] = new VkPipelineShaderStageCreateInfo { Stage = VkShaderStageFlags.FragmentBit, Module = _terrainFsModule, Name = pMain };

        // Sommet : position float (12 o) + normale et matière en SNORM8 (4 o) + géomorphing (2 floats) → stride 24.
        VkVertexInputBindingDescription binding = new()
        {
            Binding = 0,
            Stride = (ByteSize32)TerrainVertex.Stride,
            InputRate = VkVertexInputRate.Vertex,
        };
        VkVertexInputAttributeDescription* attributes = stackalloc VkVertexInputAttributeDescription[3];
        attributes[0] = new VkVertexInputAttributeDescription { Location = 0, Binding = 0, Format = VkFormat.R32G32B32SFloat, Offset = (ByteSize32)0 };
        attributes[1] = new VkVertexInputAttributeDescription { Location = 1, Binding = 0, Format = VkFormat.R8G8B8A8SNorm, Offset = (ByteSize32)12 };
        attributes[2] = new VkVertexInputAttributeDescription { Location = 2, Binding = 0, Format = VkFormat.R32G32SFloat, Offset = (ByteSize32)16 };
        var vertexInput = new VkPipelineVertexInputStateCreateInfo
        {
            VertexBindingDescriptionCount = 1,
            VertexBindingDescriptions = &binding,
            VertexAttributeDescriptionCount = 3,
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
        // Opaque : le terrain voxel couvre toute la face visible, plus de bord à fondre.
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
            DepthCompareOp = VkCompareOp.GreaterOrEqual, // profondeur inversée (near / z)
            DepthBoundsTestEnable = false,
            StencilTestEnable = false,
        };

        _terrainPipeline = _device.CreateGraphicsPipeline(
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

    // ------------------------------------------------------------------
    //  Scène : storage buffer de corps + vertex buffer de lignes
    // ------------------------------------------------------------------

    private void CreateBodiesResources()
    {
        _bodiesSetLayout = _device.CreateDescriptorSetLayout(new DescriptorSetLayoutEx.CreateInfo
        {
            Bindings =
            [
                new VkDescriptorSetLayoutBinding
                {
                    Binding = 0,
                    DescriptorType = VkDescriptorType.StorageBuffer,
                    DescriptorCount = 1,
                    StageFlags = VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit,
                },
            ],
        }, null);

        _bodiesPool = _device.CreateDescriptorPool(new DescriptorPoolEx.CreateInfo
        {
            MaxSets = FramesInFlight,
            PoolSizes = [new VkDescriptorPoolSize { Type = VkDescriptorType.StorageBuffer, DescriptorCount = FramesInFlight }],
        }, null);

        var size = (ByteSize)(SceneView.MaxBodies * SceneBody.Stride);
        for (var i = 0; i < FramesInFlight; i++)
        {
            (_bodiesBuffers[i], _bodiesMemory[i]) = CreateHostVisibleBuffer(size, VkBufferUsageFlags.StorageBufferBit);
            _bodiesMapped[i] = _device.MapMemory<SceneBody>(_bodiesMemory[i]);
            _bodiesSets[i] = _device.AllocateDescriptorSet(_bodiesPool, _bodiesSetLayout);

            var bufferInfo = new VkDescriptorBufferInfo { Buffer = _bodiesBuffers[i], Range = (ByteSize64)size };
            var write = new VkWriteDescriptorSet
            {
                DstSet = _bodiesSets[i],
                DstBinding = 0,
                DescriptorCount = 1,
                DescriptorType = VkDescriptorType.StorageBuffer,
                BufferInfo = &bufferInfo,
            };
            _device.UpdateDescriptorSets([write], []);
        }
    }

    private void CreateLineBuffers()
    {
        var size = (ByteSize)(SceneView.MaxLineVertices * LineVertex.Stride);
        for (var i = 0; i < FramesInFlight; i++)
        {
            (_linesBuffers[i], _linesMemory[i]) = CreateHostVisibleBuffer(size, VkBufferUsageFlags.VertexBufferBit);
            _linesMapped[i] = _device.MapMemory<LineVertex>(_linesMemory[i]);
        }
    }

    /// <summary>Buffer host-visible (CPU → GPU direct), façon VulkanBackend officiel.</summary>
    private (VkBuffer Buffer, VkDeviceMemory Memory) CreateHostVisibleBuffer(ByteSize size, VkBufferUsageFlags usage)
    {
        var buffer = _device.CreateBuffer(
            new VkBufferCreateInfo { Size = size, Usage = usage, SharingMode = VkSharingMode.Exclusive },
            null);
        var req = _device.GetBufferMemoryRequirements(buffer);
        var memory = _device.AllocateMemory(
            new VkMemoryAllocateInfo
            {
                AllocationSize = req.Size,
                MemoryTypeIndex = _physicalDevice.FindMemoryType(req.MemoryTypeBits, VkMemoryPropertyFlags.HostVisibleBit),
            },
            null);
        _device.BindBufferMemory(buffer, memory, ByteSize.Zero);
        return (buffer, memory);
    }

    /// <summary>
    /// Enregistre le triangle plein écran (raytracer) : upload des corps vers le
    /// storage buffer de ce slot, liaison du set 0, push constants caméra, draw.
    /// </summary>
    /// <summary>Corps (et repère d'ombre), sommets et indices des maillages de la frame vers les tampons du slot.</summary>
    private void UploadFrame(int slot)
    {
        var scene = _scene;
        var count = scene?.BodyCount ?? 0;
        if (scene is not null)
        {
            var bodies = _bodiesMapped[slot].AsSpan(SceneView.MaxBodies);
            if (count > 0)
                scene.Bodies.AsSpan(0, Math.Min(count, SceneView.StaticSlot)).CopyTo(bodies);
            // Maillages statiques : tampons GPU (première apparition) et transformation de la frame.
            EvictStatics();
            for (var k = 0; k < Math.Min(scene.StaticDraws.Count, SceneView.MaxStatics); k++)
            {
                var (mesh, origin, ax, ay, az, _, _) = scene.StaticDraws[k];
                StaticBuffers(mesh);
                var t = MemoryMarshal.Cast<SceneBody, System.Numerics.Vector4>(bodies.Slice(SceneView.StaticSlot + k, 1));
                (t[0], t[1], t[2], t[3], t[4]) = (new(origin, 0f), new(ax, 0f), new(ay, 0f), new(az, 0f), default);
            }
            // Os des peaux : un emplacement par os, après les dessins statiques.
            var boneSlot = SceneView.StaticSlot + Math.Min(scene.StaticDraws.Count, SceneView.MaxStatics);
            foreach (var (k, rows) in scene.StaticBones)
            {
                var bones = rows.Length / 3;
                if (k >= SceneView.MaxStatics || boneSlot + bones > SceneView.FarShadowSlot)
                    continue;
                var t = MemoryMarshal.Cast<SceneBody, System.Numerics.Vector4>(bodies.Slice(SceneView.StaticSlot + k, 1));
                t[4] = new System.Numerics.Vector4(boneSlot, 1f, 0f, 0f);
                for (var b = 0; b < bones; b++)
                {
                    var slotRows = MemoryMarshal.Cast<SceneBody, System.Numerics.Vector4>(bodies.Slice(boneSlot + b, 1));
                    (slotRows[0], slotRows[1], slotRows[2]) = (rows[b * 3], rows[b * 3 + 1], rows[b * 3 + 2]);
                }
                boneSlot += bones;
            }
            var lights = MemoryMarshal.Cast<SceneBody, System.Numerics.Vector4>(bodies.Slice(SceneView.LightSlot, 2));
            var beams = MemoryMarshal.Cast<SceneBody, System.Numerics.Vector4>(bodies.Slice(SceneView.LightDirSlot, 2));
            for (var i = 0; i < SceneView.MaxLights; i++)
            {
                lights[i] = i < scene.LightCount ? scene.Lights[i] : default;
                beams[i] = i < scene.LightCount ? scene.LightBeams[i] : default;
            }
            bodies[SceneView.ShadowSlot] = scene.ShadowFrame;
            bodies[SceneView.FarShadowSlot] = scene.FarShadowFrame;
            _device.FlushMappedMemoryRanges(
                [new VkMappedMemoryRange { Memory = _bodiesMemory[slot], Size = VK.WHOLE_SIZE }]);

            var vertexCount = scene.MeshVertexCount;
            var indexCount = scene.MeshIndexCount;
            if (vertexCount > 0 && indexCount > 0)
            {
                scene.MeshVertices.AsSpan(0, vertexCount).CopyTo(_meshMapped[slot].AsSpan(vertexCount));
                scene.MeshIndices.AsSpan(0, indexCount).CopyTo(_meshIndexMapped[slot].AsSpan(indexCount));
            }
        }
    }

    private void RecordScene(CommandBuffer cb, int slot)
    {
        var scene = _scene;
        var push = BuildPush(scene);
        cb.BindDescriptorSets(VkPipelineBindPoint.Graphics, _sceneLayout, 0, [_bodiesSets[slot], _textureSet], []);
        cb.PushConstants(
            _sceneLayout,
            VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit,
            0,
            MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref push, 1)));
        cb.Draw(3, 1, 0, 0);
    }

    /// <summary>Enregistre les lignes d'orbite (LineList) par-dessus la scène.</summary>
    private void RecordOrbitLines(CommandBuffer cb, int slot)
    {
        var scene = _scene;
        var count = scene?.LineVertexCount ?? 0;
        if (count == 0)
            return;

        scene!.Lines.AsSpan(0, count).CopyTo(_linesMapped[slot].AsSpan(count));
        _device.FlushMappedMemoryRanges(
            [new VkMappedMemoryRange { Memory = _linesMemory[slot], Size = VK.WHOLE_SIZE }]);

        var split = scene.LinesDepthTested || scene.DepthLinesStart < 0 ? count : Math.Clamp(scene.DepthLinesStart, 0, count);
        VkBuffer lineBuffer = _linesBuffers[slot];
        var push = BuildPush(scene);
        foreach (var (pipeline, first, n) in new[]
                 {
                     (scene.LinesDepthTested ? _linesDepthPipeline : _linesPipeline, 0, split),
                     (_linesDepthPipeline, split, count - split),
                 })
        {
            if (n <= 0)
                continue;
            cb.BindPipeline(VkPipelineBindPoint.Graphics, pipeline);
            cb.BindVertexBuffers(0, [lineBuffer], [(ByteSize64)0]);
            cb.PushConstants(
                _sceneLayout,
                VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit,
                0,
                MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref push, 1)));
            cb.Draw(n, 1, first, 0);
        }
    }

    /// <summary>Taille du bloc de push constants (le minimum garanti par Vulkan).</summary>
    private const int PushSize = 128;

    /// <summary>Bloc de push constants commun aux shaders (base caméra ; tronçon pour le terrain).</summary>
    private static ScenePush BuildPush(SceneView? s)
    {
        if (s is null)
            return default;
        return new ScenePush
        {
            Fx = (float)s.Fx, Fy = (float)s.Fy, Fz = (float)s.Fz, TanFov = s.TanFov,
            Ux = (float)s.Ux, Uy = (float)s.Uy, Uz = (float)s.Uz, Aspect = s.Aspect,
            Count = s.BodyCount, PixelAngle = s.PixelAngle, Time = s.Time,
            Vx = s.Vx, Vy = s.Vy, Vz = s.Vz, VesselRadius = s.VesselRadius,
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ScenePush
    {
        public float Fx, Fy, Fz, TanFov;
        public float Ux, Uy, Uz, Aspect;
        public float Count, PixelAngle, Time, HazeScale;
        public float Vx, Vy, Vz, VesselRadius;

        // Terrain : centre du tronçon (relatif caméra, puis repère du corps) et corps survolé.
        public float Ox, Oy, Oz, SpinCos;
        public float Cx, Cy, Cz, SpinSin;
        public float BodyRadius, Layer, SurfaceReady, Flags;
        public float HazeR, HazeG, HazeB, HazeDensity;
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
        CreateTimestamps();
    }

    // ------------------------------------------------------------------
    //  ImGui (contexte + backends officiels)
    // ------------------------------------------------------------------

    private void CreateImGui()
    {
        _imguiContext = ImGui.CreateContext();

        var io = ImGui.GetIO();
        io.ConfigFlags |= ImGuiConfigFlags.DockingEnable;
        // Clic et position (éventuellement redirigée vers la toile du cockpit) traités ensemble.
        io.ConfigInputTrickleEventQueue = false;
        ImGui.StyleColorsDark();

        // Ordre imposé par les backends : plateforme d'abord (elle enregistre le
        // hook de surface Vulkan utilisé par le backend de rendu).
        _glfwBackend = new GlfwBackend(_window, GlfwBackend.ClientApi.Vulkan);
        _backendImageCount = BackendImageCount;
        CreateImGuiRendererBackend();
    }

    /// <summary>
    /// Jeux de tampons du backend ImGui : il est appelé deux fois par frame (toile
    /// du cockpit puis écran) et change de jeu à chaque appel ; avec deux frames en
    /// vol, il en faut au moins quatre pour ne jamais réécrire un tampon lu par le GPU.
    /// </summary>
    private int BackendImageCount => Math.Max(_swapImages.Length, 2 * FramesInFlight);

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
