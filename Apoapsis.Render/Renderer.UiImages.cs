using Brutal.ImGuiApi;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;

namespace Apoapsis.Render;

/// <summary>
/// Images dans l'interface (vignettes des sauvegardes, aperçus des pièces) : une texture par clé, envoyée une fois
/// sur le GPU puis réutilisée ; une image qui ne se charge pas est retenue comme absente (pas de nouvel essai à
/// chaque image).
/// </summary>
public unsafe sealed partial class Renderer
{
    private readonly Dictionary<string, (GpuTexture Texture, ImTextureRef? Ref)> _uiImages = [];
    private VkSampler _uiSampler;

    /// <summary>Texture ImGui de l'image <paramref name="key"/>, chargée par <paramref name="load"/> la première fois (null : absente).</summary>
    public ImTextureRef? UiImage(string key, Func<PlanetImage?> load)
    {
        if (_uiImages.TryGetValue(key, out var known))
            return known.Ref;
        if (_vulkanBackend is null || load() is not { } image)
        {
            _uiImages[key] = (default, null);
            return null;
        }
        if (_uiSampler.IsNull())
            _uiSampler = _device.CreateSampler(
                new VkSamplerCreateInfo
                {
                    MagFilter = VkFilter.Linear,
                    MinFilter = VkFilter.Linear,
                    MipmapMode = VkSamplerMipmapMode.Linear,
                    AddressModeU = VkSamplerAddressMode.ClampToEdge,
                    AddressModeV = VkSamplerAddressMode.ClampToEdge,
                    AddressModeW = VkSamplerAddressMode.ClampToEdge,
                    MaxLod = 16f,
                },
                null);
        var texture = CreateTexture([image], VkImageViewType._2D);
        var reference = _vulkanBackend.AddTexture(_uiSampler, texture.View, VkImageLayout.ShaderReadOnlyOptimal);
        _uiImages[key] = (texture, reference);
        return reference;
    }

    /// <summary>Libère les images de l'interface (avant le backend ImGui).</summary>
    private void DestroyUiImages()
    {
        foreach (var (texture, reference) in _uiImages.Values)
        {
            if (reference is { } r)
                _vulkanBackend?.RemoveTexture(r);
            var t = texture;
            DestroyTexture(ref t);
        }
        _uiImages.Clear();
        if (!_uiSampler.IsNull())
            _device.DestroySampler(_uiSampler, null);
    }
}
