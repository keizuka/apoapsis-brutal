using System.Runtime.InteropServices;
using Brutal;
using Brutal.Pointers;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;

namespace Apoapsis.Render;

/// <summary>
/// Ressources GPU du terrain voxel et des textures de corps :
///
/// - une arène (vertex buffer + index buffer 16 bits) où chaque tronçon reçoit
///   une plage une fois pour toutes, libérée quand le jeu l'évince — avec
///   <see cref="FramesInFlight"/> frames de retard, le temps que le GPU cesse de la lire ;
/// - une texture 2D array (une couche 2048 × 1024 par corps) pour les sphères du
///   raytracer, et la texture pleine résolution du sol survolé pour le terrain.
/// </summary>
public unsafe sealed partial class Renderer
{
    // — Arène des tronçons (host-visible + cohérente : écriture directe, sans flush) —
    private VkBuffer _arenaVertexBuffer;
    private VkDeviceMemory _arenaVertexMemory;
    private Ptr<TerrainVertex> _arenaVertexMapped;
    private VkBuffer _arenaIndexBuffer;
    private VkDeviceMemory _arenaIndexMemory;
    private Ptr<ushort> _arenaIndexMapped;
    private readonly RangeAllocator _vertexArena = new(SceneView.TerrainArenaVertices);
    private readonly RangeAllocator _indexArena = new(SceneView.TerrainArenaIndices);
    private readonly Dictionary<int, ArenaSlot> _chunkSlots = [];
    private readonly List<(long Frame, ArenaSlot Slot)> _retired = [];
    private long _frameNumber;

    // — Textures (set 1) —
    private DescriptorSetLayoutEx _textureSetLayout = null!;
    private DescriptorPoolEx _texturePool = null!;
    private VkDescriptorSet _textureSet;
    private VkSampler _sampler;
    private VkSampler _modelSampler;
    private GpuTexture _modelTexture;
    private GpuTexture _planetTexture;
    private GpuTexture _surfaceTexture;

    /// <summary>Tronçons de terrain présents sur le GPU.</summary>
    public int TerrainChunkCount => _chunkSlots.Count;

    /// <summary>Remplissage de l'arène de sommets (0..1).</summary>
    public float TerrainArenaUsage => 1f - _vertexArena.FreeCount / (float)_vertexArena.Capacity;

    private readonly record struct ArenaSlot(int Vertex, int VertexCount, int Index, int IndexCount);

    private struct GpuTexture
    {
        public VkImage Image;
        public VkDeviceMemory Memory;
        public VkImageView View;
        public bool Ready;
    }

    // ------------------------------------------------------------------
    //  Création / destruction
    // ------------------------------------------------------------------

    private void CreateTerrainArena()
    {
        (_arenaVertexBuffer, _arenaVertexMemory) = CreateCoherentBuffer(
            (ByteSize)((long)SceneView.TerrainArenaVertices * TerrainVertex.Stride), VkBufferUsageFlags.VertexBufferBit);
        _arenaVertexMapped = _device.MapMemory<TerrainVertex>(_arenaVertexMemory);

        (_arenaIndexBuffer, _arenaIndexMemory) = CreateCoherentBuffer(
            (ByteSize)((long)SceneView.TerrainArenaIndices * sizeof(ushort)), VkBufferUsageFlags.IndexBufferBit);
        _arenaIndexMapped = _device.MapMemory<ushort>(_arenaIndexMemory);
    }

    private void CreateTextureResources()
    {
        _textureSetLayout = _device.CreateDescriptorSetLayout(new DescriptorSetLayoutEx.CreateInfo
        {
            Bindings =
            [
                new VkDescriptorSetLayoutBinding
                {
                    Binding = 0,
                    DescriptorType = VkDescriptorType.CombinedImageSampler,
                    DescriptorCount = 1,
                    StageFlags = VkShaderStageFlags.FragmentBit,
                },
                new VkDescriptorSetLayoutBinding
                {
                    Binding = 1,
                    DescriptorType = VkDescriptorType.CombinedImageSampler,
                    DescriptorCount = 1,
                    StageFlags = VkShaderStageFlags.FragmentBit,
                },
                new VkDescriptorSetLayoutBinding
                {
                    Binding = 2, // toile de la planche de bord du cockpit
                    DescriptorType = VkDescriptorType.CombinedImageSampler,
                    DescriptorCount = 1,
                    StageFlags = VkShaderStageFlags.FragmentBit,
                },
                new VkDescriptorSetLayoutBinding
                {
                    Binding = 4, // carte d'ombre (profondeur vue du Soleil)
                    DescriptorType = VkDescriptorType.CombinedImageSampler,
                    DescriptorCount = 1,
                    StageFlags = VkShaderStageFlags.FragmentBit,
                },
                new VkDescriptorSetLayoutBinding
                {
                    Binding = 3, // textures des modèles 3D (glTF), une couche par image
                    DescriptorType = VkDescriptorType.CombinedImageSampler,
                    DescriptorCount = 1,
                    StageFlags = VkShaderStageFlags.FragmentBit,
                },
            ],
        }, null);

        _texturePool = _device.CreateDescriptorPool(new DescriptorPoolEx.CreateInfo
        {
            MaxSets = 1,
            PoolSizes = [new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = 5 }],
        }, null);
        _textureSet = _device.AllocateDescriptorSet(_texturePool, _textureSetLayout);

        // Longitude : on boucle (méridien 180°) ; latitude : bord collé aux pôles.
        var anisotropy = _physicalDevice.GetProperties().Limits.MaxSamplerAnisotropy;
        _sampler = _device.CreateSampler(
            new VkSamplerCreateInfo
            {
                MagFilter = VkFilter.Linear,
                MinFilter = VkFilter.Linear,
                MipmapMode = VkSamplerMipmapMode.Linear,
                AddressModeU = VkSamplerAddressMode.Repeat,
                AddressModeV = VkSamplerAddressMode.ClampToEdge,
                AddressModeW = VkSamplerAddressMode.ClampToEdge,
                MaxLod = 32f,
                AnisotropyEnable = false,
                MaxAnisotropy = Math.Min(anisotropy, 1f),
            },
            null);

        // Modèles : répétition dans les deux sens (coordonnées de texture des glTF).
        _modelSampler = _device.CreateSampler(
            new VkSamplerCreateInfo
            {
                MagFilter = VkFilter.Linear,
                MinFilter = VkFilter.Linear,
                MipmapMode = VkSamplerMipmapMode.Linear,
                AddressModeU = VkSamplerAddressMode.Repeat,
                AddressModeV = VkSamplerAddressMode.Repeat,
                AddressModeW = VkSamplerAddressMode.ClampToEdge,
                MaxLod = 32f,
            },
            null);

        // Textures de remplacement 1 × 1 en attendant le décodage des vraies.
        var gray = new PlanetImage { Width = 1, Height = 1, Rgba = [115, 115, 115, 255] };
        _modelTexture = CreateTexture([new PlanetImage { Width = 1, Height = 1, Rgba = [255, 255, 255, 255] }], VkImageViewType._2DArray);
        _planetTexture = CreateTexture([gray], VkImageViewType._2DArray);
        _surfaceTexture = CreateTexture([gray], VkImageViewType._2D);
        CreateCanvas();
        CreateShadowResources();
        WriteTextureDescriptors();
    }

    private void DestroyTerrainResources()
    {
        _device.DestroyBuffer(_arenaVertexBuffer, null);
        _device.FreeMemory(_arenaVertexMemory, null);
        _device.DestroyBuffer(_arenaIndexBuffer, null);
        _device.FreeMemory(_arenaIndexMemory, null);

        DestroyTexture(ref _planetTexture);
        DestroyTexture(ref _surfaceTexture);
        DestroyTexture(ref _modelTexture);
        DestroyCanvas();
        DestroyShadowResources();
        _device.DestroySampler(_sampler, null);
        _device.DestroySampler(_modelSampler, null);
        _texturePool.Dispose();
        _textureSetLayout.Dispose();
    }

    private (VkBuffer Buffer, VkDeviceMemory Memory) CreateCoherentBuffer(ByteSize size, VkBufferUsageFlags usage)
    {
        var buffer = _device.CreateBuffer(
            new VkBufferCreateInfo { Size = size, Usage = usage, SharingMode = VkSharingMode.Exclusive },
            null);
        var req = _device.GetBufferMemoryRequirements(buffer);
        var memory = _device.AllocateMemory(
            new VkMemoryAllocateInfo
            {
                AllocationSize = req.Size,
                MemoryTypeIndex = _physicalDevice.FindMemoryType(
                    req.MemoryTypeBits, VkMemoryPropertyFlags.HostVisibleBit | VkMemoryPropertyFlags.HostCoherentBit),
            },
            null);
        _device.BindBufferMemory(buffer, memory, ByteSize.Zero);
        return (buffer, memory);
    }

    // ------------------------------------------------------------------
    //  Mises à jour venues de la scène (avant l'enregistrement de la frame)
    // ------------------------------------------------------------------

    /// <summary>Textures et tronçons demandés par le jeu : téléversement, libérations différées.</summary>
    private void ApplySceneResources(SceneView? scene)
    {
        _frameNumber++;

        // Les plages rendues il y a assez longtemps ne sont plus lues par le GPU.
        for (var i = _retired.Count - 1; i >= 0; i--)
        {
            if (_frameNumber - _retired[i].Frame <= FramesInFlight)
                continue;
            var slot = _retired[i].Slot;
            _vertexArena.Free(slot.Vertex, slot.VertexCount);
            _indexArena.Free(slot.Index, slot.IndexCount);
            _retired.RemoveAt(i);
        }

        if (scene is null)
            return;

        if (scene.PlanetLayers is { Length: > 0 } layers)
        {
            scene.PlanetLayers = null;
            ReplaceTexture(ref _planetTexture, layers, VkImageViewType._2DArray);
        }

        if (scene.ModelLayers is { Length: > 0 } models)
        {
            scene.ModelLayers = null;
            ReplaceTexture(ref _modelTexture, models, VkImageViewType._2DArray);
        }

        if (scene.SurfaceImage is { } surface)
        {
            scene.SurfaceImage = null;
            ReplaceTexture(ref _surfaceTexture, [surface], VkImageViewType._2D);
        }

        foreach (var id in scene.TerrainFrees)
        {
            if (_chunkSlots.Remove(id, out var slot))
                _retired.Add((_frameNumber, slot));
        }
        scene.TerrainFrees.Clear();

        var vertices = _arenaVertexMapped.AsSpan(SceneView.TerrainArenaVertices);
        var indices = _arenaIndexMapped.AsSpan(SceneView.TerrainArenaIndices);
        foreach (var upload in scene.TerrainUploads)
        {
            var v = _vertexArena.Allocate(upload.Vertices.Length);
            var k = v < 0 ? -1 : _indexArena.Allocate(upload.Indices.Length);
            if (v < 0 || k < 0)
            {
                if (v >= 0)
                    _vertexArena.Free(v, upload.Vertices.Length);
                Console.WriteLine($"[apoapsis] arène de terrain pleine : tronçon {upload.Id} ignoré");
                continue;
            }

            upload.Vertices.CopyTo(vertices[v..]);
            upload.Indices.CopyTo(indices[k..]);
            _chunkSlots[upload.Id] = new ArenaSlot(v, upload.Vertices.Length, k, upload.Indices.Length);
        }
        scene.TerrainUploads.Clear();
    }

    // ------------------------------------------------------------------
    //  Enregistrement
    // ------------------------------------------------------------------

    /// <summary>Un DrawIndexed par tronçon visible, son centre en push constant.</summary>
    private void RecordTerrain(CommandBuffer cb)
    {
        var scene = _scene;
        if (scene is null || scene.TerrainDraws.Count == 0)
            return;

        cb.BindPipeline(VkPipelineBindPoint.Graphics, _terrainPipeline);
        VkBuffer vertexBuffer = _arenaVertexBuffer;
        cb.BindVertexBuffers(0, [vertexBuffer], [(ByteSize64)0]);
        cb.BindIndexBuffer(_arenaIndexBuffer, (ByteSize64)0, VkIndexType.UInt16);

        var push = BuildPush(scene);
        push.SpinCos = scene.TerrainSpinCos;
        push.Count = scene.TerrainSplitFactor; // misc.x : libre pour le terrain, sert au géomorphing
        push.SpinSin = scene.TerrainSpinSin;
        push.BodyRadius = scene.TerrainRadius;
        push.Layer = scene.TerrainLayer;
        push.SurfaceReady = scene.TerrainSurfaceReady && _surfaceTexture.Ready ? 1f : 0f;
        // Drapeaux : 1 = mer ; + 2 × (couche de nuit + 1).
        push.Flags = (scene.TerrainHasSea ? 1f : 0f) + 2f * (scene.TerrainNightLayer + 1f);
        push.HazeR = scene.TerrainHaze.X;
        push.HazeG = scene.TerrainHaze.Y;
        push.HazeB = scene.TerrainHaze.Z;
        push.HazeDensity = scene.TerrainCloudLayer; // haze.a : couche des nuages (−1 : aucune)
        push.HazeScale = scene.TerrainHazeScale;

        foreach (var draw in scene.TerrainDraws)
        {
            if (!_chunkSlots.TryGetValue(draw.ChunkId, out var slot))
                continue;

            push.Ox = draw.Ox; push.Oy = draw.Oy; push.Oz = draw.Oz;
            push.Cx = draw.Cx; push.Cy = draw.Cy; push.Cz = draw.Cz;
            cb.PushConstants(
                _sceneLayout,
                VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit,
                0,
                MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref push, 1)));
            cb.DrawIndexed(slot.IndexCount, 1, slot.Index, slot.Vertex, 0);
        }
    }

    // ------------------------------------------------------------------
    //  Textures
    // ------------------------------------------------------------------

    private void ReplaceTexture(ref GpuTexture texture, PlanetImage?[] layers, VkImageViewType viewType)
    {
        var images = layers.Where(l => l is not null).Select(l => l!).ToArray();
        if (images.Length != layers.Length || images.Any(i => i.Width != images[0].Width || i.Height != images[0].Height))
        {
            Console.WriteLine("[apoapsis] couches de texture manquantes ou de tailles différentes : ignorées");
            return;
        }

        // Rare (chargement, changement de corps) : on attend simplement le GPU.
        _device.WaitIdle();
        var fresh = CreateTexture(images, viewType);
        DestroyTexture(ref texture);
        texture = fresh;
        texture.Ready = true;
        WriteTextureDescriptors();
    }

    private void WriteTextureDescriptors()
    {
        var planets = new VkDescriptorImageInfo
        {
            Sampler = _sampler,
            ImageView = _planetTexture.View,
            ImageLayout = VkImageLayout.ShaderReadOnlyOptimal,
        };
        var surface = new VkDescriptorImageInfo
        {
            Sampler = _sampler,
            ImageView = _surfaceTexture.View,
            ImageLayout = VkImageLayout.ShaderReadOnlyOptimal,
        };
        var canvas = new VkDescriptorImageInfo
        {
            Sampler = _sampler,
            ImageView = _canvasView,
            ImageLayout = VkImageLayout.ShaderReadOnlyOptimal,
        };
        var shadow = new VkDescriptorImageInfo
        {
            Sampler = _shadowSampler,
            ImageView = _shadowView,
            ImageLayout = VkImageLayout.ShaderReadOnlyOptimal,
        };
        var models = new VkDescriptorImageInfo
        {
            Sampler = _modelSampler,
            ImageView = _modelTexture.View,
            ImageLayout = VkImageLayout.ShaderReadOnlyOptimal,
        };
        _device.UpdateDescriptorSets(
        [
            new VkWriteDescriptorSet
            {
                DstSet = _textureSet,
                DstBinding = 0,
                DescriptorCount = 1,
                DescriptorType = VkDescriptorType.CombinedImageSampler,
                ImageInfo = &planets,
            },
            new VkWriteDescriptorSet
            {
                DstSet = _textureSet,
                DstBinding = 1,
                DescriptorCount = 1,
                DescriptorType = VkDescriptorType.CombinedImageSampler,
                ImageInfo = &surface,
            },
            new VkWriteDescriptorSet
            {
                DstSet = _textureSet,
                DstBinding = 2,
                DescriptorCount = 1,
                DescriptorType = VkDescriptorType.CombinedImageSampler,
                ImageInfo = &canvas,
            },
            new VkWriteDescriptorSet
            {
                DstSet = _textureSet,
                DstBinding = 3,
                DescriptorCount = 1,
                DescriptorType = VkDescriptorType.CombinedImageSampler,
                ImageInfo = &models,
            },
            new VkWriteDescriptorSet
            {
                DstSet = _textureSet,
                DstBinding = 4,
                DescriptorCount = 1,
                DescriptorType = VkDescriptorType.CombinedImageSampler,
                ImageInfo = &shadow,
            },
        ], []);
    }

    /// <summary>Image RGBA8 avec mips (une couche par image), remplie via un tampon de transfert.</summary>
    private GpuTexture CreateTexture(PlanetImage[] layers, VkImageViewType viewType)
    {
        var width = layers[0].Width;
        var height = layers[0].Height;
        foreach (var layer in layers)
            layer.BuildMips();
        var mipCount = PlanetImage.MipCount(width, height);
        var layerCount = layers.Length;

        var image = _device.CreateImage(
            new VkImageCreateInfo
            {
                ImageType = VkImageType._2D,
                Format = VkFormat.R8G8B8A8UNorm,
                Extent = new VkExtent3D { Width = width, Height = height, Depth = 1 },
                MipLevels = mipCount,
                ArrayLayers = layerCount,
                Samples = VkSampleCountFlags._1Bit,
                Tiling = VkImageTiling.Optimal,
                Usage = VkImageUsageFlags.SampledBit | VkImageUsageFlags.TransferDstBit,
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

        // Tampon de transfert : toutes les couches, tous les niveaux, à la suite.
        long total = 0;
        foreach (var layer in layers)
        {
            total += layer.Rgba.Length;
            foreach (var mip in layer.Mips!)
                total += mip.Length;
        }

        var (staging, stagingMemory) = CreateCoherentBuffer((ByteSize)total, VkBufferUsageFlags.TransferSrcBit);
        var mapped = _device.MapMemory<byte>(stagingMemory).AsSpan((int)Math.Min(total, int.MaxValue));
        var regions = new VkBufferImageCopy[layerCount * mipCount];
        long offset = 0;
        var r = 0;
        for (var l = 0; l < layerCount; l++)
        {
            for (var m = 0; m < mipCount; m++)
            {
                var data = m == 0 ? layers[l].Rgba : layers[l].Mips![m - 1];
                data.CopyTo(mapped[(int)offset..]);
                regions[r++] = new VkBufferImageCopy
                {
                    BufferOffset = (ByteSize64)(ulong)offset,
                    ImageSubresource = new VkImageSubresourceLayers
                    {
                        AspectMask = VkImageAspectFlags.ColorBit,
                        MipLevel = m,
                        BaseArrayLayer = l,
                        LayerCount = 1,
                    },
                    ImageExtent = new VkExtent3D
                    {
                        Width = Math.Max(width >> m, 1),
                        Height = Math.Max(height >> m, 1),
                        Depth = 1,
                    },
                };
                offset += data.Length;
            }
        }

        var range = new VkImageSubresourceRange
        {
            AspectMask = VkImageAspectFlags.ColorBit,
            LevelCount = mipCount,
            LayerCount = layerCount,
        };

        SubmitOnce(cb =>
        {
            cb.PipelineBarrier(
                VkPipelineStageFlags.TopOfPipeBit,
                VkPipelineStageFlags.TransferBit,
                VkDependencyFlags.None,
                [], [],
                [
                    new VkImageMemoryBarrier
                    {
                        SrcAccessMask = VkAccessFlags.None,
                        DstAccessMask = VkAccessFlags.TransferWriteBit,
                        OldLayout = VkImageLayout.Undefined,
                        NewLayout = VkImageLayout.TransferDstOptimal,
                        SrcQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                        DstQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                        Image = image,
                        SubresourceRange = range,
                    },
                ]);
            cb.CopyBufferToImage(staging, image, VkImageLayout.TransferDstOptimal, regions);
            cb.PipelineBarrier(
                VkPipelineStageFlags.TransferBit,
                VkPipelineStageFlags.FragmentShaderBit,
                VkDependencyFlags.None,
                [], [],
                [
                    new VkImageMemoryBarrier
                    {
                        SrcAccessMask = VkAccessFlags.TransferWriteBit,
                        DstAccessMask = VkAccessFlags.ShaderReadBit,
                        OldLayout = VkImageLayout.TransferDstOptimal,
                        NewLayout = VkImageLayout.ShaderReadOnlyOptimal,
                        SrcQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                        DstQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                        Image = image,
                        SubresourceRange = range,
                    },
                ]);
        });

        _device.DestroyBuffer(staging, null);
        _device.FreeMemory(stagingMemory, null);

        var view = _device.CreateImageView(
            new VkImageViewCreateInfo
            {
                Image = image,
                ViewType = viewType,
                Format = VkFormat.R8G8B8A8UNorm,
                SubresourceRange = range,
            },
            null);

        return new GpuTexture { Image = image, Memory = memory, View = view };
    }

    private void DestroyTexture(ref GpuTexture texture)
    {
        if (texture.Image.IsNull())
            return;
        _device.DestroyImageView(texture.View, null);
        _device.DestroyImage(texture.Image, null);
        _device.FreeMemory(texture.Memory, null);
        texture = default;
    }

    /// <summary>Enregistre, soumet et attend un tampon de commandes jetable.</summary>
    private void SubmitOnce(Action<CommandBuffer> record)
    {
        var cb = _device.AllocateCommandBuffer(
            new VkCommandBufferAllocateInfo
            {
                CommandPool = _cmdPool,
                Level = VkCommandBufferLevel.Primary,
            });
        cb.Begin(new VkCommandBufferBeginInfo { Flags = VkCommandBufferUsageFlags.OneTimeSubmitBit });
        record(cb);
        cb.End();

        var fence = _device.CreateFence(new VkFenceCreateInfo(), null);
        _graphicsQueue.Submit([], [], [cb], [], fence);
        _device.WaitForFence(fence, -1);
        _device.DestroyFence(fence, null);
        _device.FreeCommandBuffers(_cmdPool, [cb]);
    }
}
