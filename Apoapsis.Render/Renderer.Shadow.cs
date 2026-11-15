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
/// Ombres projetées par le Soleil sur les maillages (vaisseau, complexe de lancement) :
/// carte de profondeur orthographique de 2048² rendue avant la passe principale autour du
/// vaisseau. Son repère (centre, axes, demi-côté, profondeur) est rangé dans le dernier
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
    private VkSampler _shadowSampler;

    private void CreateShadowResources()
    {
        (_shadowImage, _shadowMemory, _shadowView) = CreateAttachment(
            VkFormat.D32SFloat, VkImageUsageFlags.DepthStencilAttachmentBit | VkImageUsageFlags.SampledBit, VkImageAspectFlags.DepthBit,
            ShadowSize, ShadowSize);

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
                Width = ShadowSize,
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
    }

    private void CreateShadowPipeline()
    {
        var main = "main\0"u8;
        var pMain = (byte*)Unsafe.AsPointer(ref MemoryMarshal.GetReference(main));
        var stage = new VkPipelineShaderStageCreateInfo { Stage = VkShaderStageFlags.VertexBit, Module = _shadowVsModule, Name = pMain };
        var binding = new VkVertexInputBindingDescription { Binding = 0, Stride = (ByteSize32)MeshVertex.Stride, InputRate = VkVertexInputRate.Vertex };
        // Position, et « local » où une peau statique range ses influences (voir mesh.vert).
        var attributes = stackalloc VkVertexInputAttributeDescription[2];
        attributes[0] = new VkVertexInputAttributeDescription { Location = 0, Binding = 0, Format = VkFormat.R32G32B32SFloat, Offset = (ByteSize32)0 };
        attributes[1] = new VkVertexInputAttributeDescription { Location = 1, Binding = 0, Format = VkFormat.R32G32B32SFloat, Offset = (ByteSize32)28 };
        var vertexInput = new VkPipelineVertexInputStateCreateInfo
        {
            VertexBindingDescriptionCount = 1,
            VertexBindingDescriptions = &binding,
            VertexAttributeDescriptionCount = 2,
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
        _shadowPipeline = _device.CreateGraphicsPipeline(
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
            RenderArea = new VkRect2D { Extent = new VkExtent2D { Width = ShadowSize, Height = ShadowSize } },
            ClearValueCount = 1,
            ClearValues = &clear,
        }, VkSubpassContents.Inline);

        var indexCount = scene?.MeshOpaqueCount ?? 0;
        if (scene is not null && scene.ShadowExtent > 0f && (indexCount > 0 || scene.StaticDraws.Count > 0))
        {
            cb.BindPipeline(VkPipelineBindPoint.Graphics, _shadowPipeline);
            cb.SetViewport(0, [new VkViewport { Width = ShadowSize, Height = ShadowSize, MaxDepth = 1f }]);
            cb.SetScissor(0, [new VkRect2D { Extent = new VkExtent2D { Width = ShadowSize, Height = ShadowSize } }]);
            cb.BindDescriptorSets(VkPipelineBindPoint.Graphics, _sceneLayout, 0, [_bodiesSets[slot], _textureSet], []);
            VkBuffer vertexBuffer = _meshBuffers[slot];
            cb.BindVertexBuffers(0, [vertexBuffer], [(ByteSize64)0]);
            cb.BindIndexBuffer(_meshIndexBuffers[slot], (ByteSize64)0, VkIndexType.UInt32);
            var push = BuildPush(scene);
            cb.PushConstants(_sceneLayout, VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit, 0,
                MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref push, 1)));
            if (indexCount > 0)
                cb.DrawIndexed(indexCount, 1, 0, 0, 0);
            DrawStatics(cb, scene, shadowPass: true);
        }
        cb.EndRenderPass();
    }
}
