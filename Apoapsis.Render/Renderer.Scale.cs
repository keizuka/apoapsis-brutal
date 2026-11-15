using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;

namespace Apoapsis.Render;

/// <summary>
/// Rendu à résolution réduite : la scène (ciel, terrain, maillages, poste, lignes) est dessinée
/// dans une image hors écran plus petite, agrandie (filtre linéaire) sur l'image de l'écran,
/// puis l'interface se dessine par-dessus à pleine résolution. Gros gain sur un GPU intégré.
/// </summary>
public unsafe sealed partial class Renderer
{
    /// <summary>Échelle du rendu de la scène (0,5 … 1) ; 1 : rendu direct à la taille de l'écran.</summary>
    public static float RenderScale { get; set; } = 1f;

    private VkImage _scaledColor, _scaledDepth;
    private VkDeviceMemory _scaledColorMemory, _scaledDepthMemory;
    private VkImageView _scaledColorView, _scaledDepthView;
    private VkFramebuffer _scaledFramebuffer;
    private VkExtent2D _scaledExtent;
    private VkRenderPass _uiPass;
    private bool _uiPassReady;
    private bool _scaledReady;

    /// <summary>L'écran accepte d'être la destination d'une copie (sinon pas de rendu réduit).</summary>
    private bool _swapCanBlit;

    /// <summary>Taille de la passe en cours (écran, ou image réduite).</summary>
    private VkExtent2D _passExtent;

    /// <summary>Le rendu réduit sert cette image : échelle sous 1, ressources prêtes, l'écran accepte la copie.</summary>
    private bool Scaled => _scaledReady && RenderScale < 0.999f;

    private (VkImage Image, VkDeviceMemory Memory, VkImageView View) CreateImage2D(VkExtent2D extent, VkFormat format,
        VkImageUsageFlags usage, VkImageAspectFlags aspect)
    {
        var image = _device.CreateImage(
            new VkImageCreateInfo
            {
                ImageType = VkImageType._2D,
                Format = format,
                Extent = new VkExtent3D { Width = extent.Width, Height = extent.Height, Depth = 1 },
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

    /// <summary>Image réduite (couleur + profondeur), son framebuffer, et la passe de l'interface (qui garde l'image).</summary>
    private void CreateScaleResources()
    {
        if (!_uiPassReady)
            CreateUiPass();
        _scaledReady = false;
        if (!_swapCanBlit)
            return;
        var scale = Math.Clamp(RenderScale, 0.5f, 1f);
        _scaledExtent = new VkExtent2D
        {
            Width = Math.Max(1, (int)(_extent.Width * scale)),
            Height = Math.Max(1, (int)(_extent.Height * scale)),
        };
        (_scaledColor, _scaledColorMemory, _scaledColorView) = CreateImage2D(_scaledExtent, _surfaceFormat.Format,
            VkImageUsageFlags.ColorAttachmentBit | VkImageUsageFlags.TransferSrcBit, VkImageAspectFlags.ColorBit);
        (_scaledDepth, _scaledDepthMemory, _scaledDepthView) = CreateImage2D(_scaledExtent, VkFormat.D32SFloat,
            VkImageUsageFlags.DepthStencilAttachmentBit, VkImageAspectFlags.DepthBit);
        VkImageView* attachments = stackalloc VkImageView[2];
        attachments[0] = _scaledColorView;
        attachments[1] = _scaledDepthView;
        _scaledFramebuffer = _device.CreateFramebuffer(
            new VkFramebufferCreateInfo
            {
                RenderPass = _renderPass,
                AttachmentCount = 2,
                Attachments = attachments,
                Width = _scaledExtent.Width,
                Height = _scaledExtent.Height,
                Layers = 1,
            },
            null);
        _scaledReady = true;
        _scaledFor = scale;
    }

    private float _scaledFor = 1f;

    private void DestroyScaleResources()
    {
        if (!_scaledReady)
            return;
        _device.DestroyFramebuffer(_scaledFramebuffer, null);
        foreach (var (image, memory, view) in new[] { (_scaledColor, _scaledColorMemory, _scaledColorView), (_scaledDepth, _scaledDepthMemory, _scaledDepthView) })
        {
            _device.DestroyImageView(view, null);
            _device.DestroyImage(image, null);
            _device.FreeMemory(memory, null);
        }
        _scaledReady = false;
    }

    /// <summary>Échelle changée (options) : l'image réduite est refaite à la nouvelle taille.</summary>
    private void RefreshScaleResources()
    {
        if (Math.Abs(Math.Clamp(RenderScale, 0.5f, 1f) - _scaledFor) < 1e-3f || RenderScale >= 0.999f && !_scaledReady)
            return;
        _device.WaitIdle();
        DestroyScaleResources();
        if (RenderScale < 0.999f)
            CreateScaleResources();
        else
            _scaledFor = 1f;
    }

    /// <summary>Passe de l'interface : même format que la passe principale, mais l'image agrandie est gardée.</summary>
    private void CreateUiPass()
    {
        VkAttachmentDescription* attachments = stackalloc VkAttachmentDescription[2];
        attachments[0] = new VkAttachmentDescription
        {
            Format = _surfaceFormat.Format,
            Samples = VkSampleCountFlags._1Bit,
            LoadOp = VkAttachmentLoadOp.Load,
            StoreOp = VkAttachmentStoreOp.Store,
            StencilLoadOp = VkAttachmentLoadOp.DontCare,
            StencilStoreOp = VkAttachmentStoreOp.DontCare,
            InitialLayout = VkImageLayout.TransferDstOptimal,
            FinalLayout = VkImageLayout.PresentSrcKHR,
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
        // L'agrandissement (copie) doit être fini avant que l'interface ne dessine dessus.
        var dependency = new VkSubpassDependency
        {
            SrcSubpass = VK.SUBPASS_EXTERNAL,
            DstSubpass = 0,
            SrcStageMask = VkPipelineStageFlags.TransferBit,
            DstStageMask = VkPipelineStageFlags.ColorAttachmentOutputBit | VkPipelineStageFlags.EarlyFragmentTestsBit,
            SrcAccessMask = VkAccessFlags.TransferWriteBit,
            DstAccessMask = VkAccessFlags.ColorAttachmentReadBit | VkAccessFlags.ColorAttachmentWriteBit | VkAccessFlags.DepthStencilAttachmentWriteBit,
        };
        _uiPass = _device.CreateRenderPass(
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
        _uiPassReady = true;
    }

    /// <summary>
    /// Agrandit l'image réduite sur l'image de l'écran : transitions (réduite → source de copie,
    /// écran → destination), copie filtrée ; la passe de l'interface reprend l'écran ensuite.
    /// </summary>
    private void RecordUpscale(CommandBuffer cb, int imageIndex)
    {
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
                    Image = _scaledColor,
                    SubresourceRange = range,
                },
                new VkImageMemoryBarrier
                {
                    SrcAccessMask = VkAccessFlags.None,
                    DstAccessMask = VkAccessFlags.TransferWriteBit,
                    OldLayout = VkImageLayout.Undefined,
                    NewLayout = VkImageLayout.TransferDstOptimal,
                    SrcQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                    DstQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                    Image = _swapImages[imageIndex],
                    SubresourceRange = range,
                },
            ]);
        var layers = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, LayerCount = 1 };
        var blit = new VkImageBlit { SrcSubresource = layers, DstSubresource = layers };
        blit.SrcOffsets[1] = new VkOffset3D { X = _scaledExtent.Width, Y = _scaledExtent.Height, Z = 1 };
        blit.DstOffsets[1] = new VkOffset3D { X = _extent.Width, Y = _extent.Height, Z = 1 };
        cb.BlitImage(_scaledColor, VkImageLayout.TransferSrcOptimal, _swapImages[imageIndex], VkImageLayout.TransferDstOptimal,
            [blit], VkFilter.Linear);
    }
}
