using System.IO;
using System.Threading.Tasks;
using Robust.Client.ResourceManagement;
using Robust.Shared.Configuration;
using Robust.Shared.Graphics;

namespace Content.OpenSpace.Client.ImageVisuals;

/// <summary>
/// A lazy, typed entry in Robust's resource cache. TextureResource would reopen the file
/// after validation and decode synchronously. Here validation and decoding share a snapshot.
/// </summary>
internal sealed class ImageVisualsResource : BaseResource, IBaseResource
{
    // At most four 64 MiB RGBA textures, including pending loads. Never evict a live window.
    private const int Capacity = 4;
    private IResourceCache _cache = default!;
    private IClyde _clyde = default!;
    private IConfigurationManager _config = default!;
    private ISawmill _log = default!;
    private ResPath _path;
    private OwnedTexture? _texture;
    private int _fileSize;
    private byte[]? _uploadedSource;
    private int _viewers;
    private bool _disposed;
    private Task<ImageVisualsError>? _pending;

    static bool IBaseResource.CanBeRemoved => true;
    internal Texture? Texture => _texture;

    public override void Load(IDependencyCollection dependencies, ResPath path)
    {
        _path = path;
        _cache = dependencies.Resolve<IResourceCache>();
        _config = dependencies.Resolve<IConfigurationManager>();
        _clyde = dependencies.Resolve<IClyde>();
        _log = dependencies.Resolve<ILogManager>().GetSawmill("image-visuals");
    }

    internal static ImageVisualsResource? Acquire(IResourceCache cache, ResPath path)
    {
        if (StaticWebP.CheckPath(path) != ImageVisualsError.None)
            return null;

        var count = 0;
        ResPath? idle = null;
        foreach (var (key, entry) in cache.GetAllResources<ImageVisualsResource>())
        {
            if (key == path)
            {
                entry._viewers++;
                return entry;
            }

            count++;
            if (entry._viewers == 0 && entry._pending == null)
                idle ??= key;
        }

        if (count >= Capacity && (idle == null || !cache.TryRemoveResource<ImageVisualsResource>(idle.Value)))
            return null;

        var resource = cache.GetResource<ImageVisualsResource>(path, false);
        resource._viewers++;
        return resource;
    }

    internal void Release()
    {
        _viewers--;
        if (_viewers == 0 && _pending == null && _texture == null)
            _cache.TryRemoveResource<ImageVisualsResource>(_path);
    }

    internal async Task<ImageVisualsError> GetTextureAsync()
    {
        if (_pending != null)
            return await _pending;

        var limits = ImageVisualsLimits.Read(_config);
        if (_texture != null && _uploadedSource == null)
            return CheckCached(limits);

        try
        {
            _pending = LoadAsync(limits);
            return await _pending;
        }
        finally
        {
            _pending = null;
            if (!_disposed && _viewers == 0 && _texture == null)
                _cache.TryRemoveResource<ImageVisualsResource>(_path);
        }
    }

    private ImageVisualsError CheckCached(ImageVisualsLimits limits)
    {
        if (_fileSize > limits.FileBytes)
            return ImageVisualsError.FileSize;
        return limits.Allows(_texture!.Size) ? ImageVisualsError.None : ImageVisualsError.Dimensions;
    }

    private async Task<ImageVisualsError> LoadAsync(ImageVisualsLimits limits)
    {
        try
        {
            if (!_cache.TryContentFileRead(_path, out var stream))
                return ImageVisualsError.Missing;

            // Open the VFS stream on the engine thread. Only the private stream and bytes
            // cross the thread boundary. The continuation uploads the pixels on the UI thread.
            var (error, bytes) = await Task.Run(() => ReadSnapshot(stream, limits));
            if (error != ImageVisualsError.None || _disposed || _viewers == 0)
                return error;

            if (_texture != null)
            {
                if (bytes.AsSpan().SequenceEqual(_uploadedSource))
                    return CheckCached(limits);

                // An admin replaced an upload while another window still owns the old image.
                if (_viewers > 1)
                    return ImageVisualsError.Busy;

                _texture.Dispose();
                _texture = null;
                _uploadedSource = null;
            }

            var decoded = await Task.Run(() => StaticWebP.Decode(bytes, limits));
            using var image = decoded.Image;
            if (image == null)
                return decoded.Error;
            if (_disposed || _viewers == 0)
                return ImageVisualsError.None;

            var parameters = TextureLoadParameters.Default;
            parameters.SampleParameters = new TextureSampleParameters { Filter = true };
            _texture = _clyde.LoadTextureFromImage(image, _path.CanonPath, parameters);
            _fileSize = bytes.Length;
            if (_path.CanonPath.StartsWith("/Uploaded/", StringComparison.Ordinal))
                _uploadedSource = bytes;
            return ImageVisualsError.None;
        }
        catch (Exception e)
        {
            _log.Warning("WebP load failed ({ExceptionType})", e.GetType().Name);
            return ImageVisualsError.Corrupt;
        }
    }

    private static (ImageVisualsError, byte[]) ReadSnapshot(Stream stream, ImageVisualsLimits limits)
    {
        using (stream)
        {
            var result = StaticWebP.Read(stream, limits.FileBytes, out var bytes);
            return (result, bytes);
        }
    }

    public override void Dispose()
    {
        _disposed = true;
        _texture?.Dispose();
        _texture = null;
        _uploadedSource = null;
        base.Dispose();
    }
}
