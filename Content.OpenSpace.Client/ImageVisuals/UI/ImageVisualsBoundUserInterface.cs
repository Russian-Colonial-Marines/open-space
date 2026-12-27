using System.Globalization;
using System.Threading.Tasks;
using Content.Client.Localizations;
using Content.OpenSpace.Shared.ImageVisuals;
using JetBrains.Annotations;
using Robust.Client.ResourceManagement;

namespace Content.OpenSpace.Client.ImageVisuals.UI;

[UsedImplicitly]
public sealed partial class ImageVisualsBoundUserInterface(EntityUid owner, Enum uiKey) : BoundUserInterface(owner, uiKey)
{
    [Dependency] private IResourceCache _cache = default!;
    [Dependency] private ILocalizationManager _loc = default!;
    [Dependency] private DynamicLocalizationManager _localization = default!;
    [Dependency] private ILogManager _logs = default!;

    private ImageVisualsWindow? _window;
    private ImageVisualsResource? _resource;
    private ImageVisualsError _error;

    protected override void Open()
    {
        base.Open();
        if (_window != null)
            return;

        _window = this.CreateWindow<ImageVisualsWindow>();
        _localization.CultureChanged += OnCultureChanged;
        if (!EntMan.TryGetComponent<ImageVisualsComponent>(Owner, out var component))
        {
            SetError(ImageVisualsError.Path);
            return;
        }

        _window.Configure(Title(component), Description(component), component.InitialSize);
        _ = DisplayAsync(_window, component.ImagePath);
    }

    private async Task DisplayAsync(ImageVisualsWindow window, ResPath path)
    {
        var error = StaticWebP.CheckPath(path);
        if (error != ImageVisualsError.None)
        {
            SetError(error);
            return;
        }

        try
        {
            _resource = ImageVisualsResource.Acquire(_cache, path);
            error = _resource == null ? ImageVisualsError.Busy : await _resource.GetTextureAsync();
        }
        catch (Exception e)
        {
            _logs.GetSawmill("image-visuals").Warning("Cannot access image for {Owner} ({ExceptionType})",
                Owner, e.GetType().Name);
            error = ImageVisualsError.Corrupt;
        }

        if (!IsOpened || _window != window)
            return;

        if (!EntMan.TryGetComponent<ImageVisualsComponent>(Owner, out var current) || current.ImagePath != path)
        {
            Close();
            return;
        }

        if (error != ImageVisualsError.None || _resource?.Texture == null)
        {
            SetError(error == ImageVisualsError.None ? ImageVisualsError.Corrupt : error);
            return;
        }

        window.ShowImage(_resource.Texture);
    }

    private string Title(ImageVisualsComponent component)
    {
        if (component.Title is { } key && _loc.TryGetString(key, out var title))
            return title;

        return EntMan.GetComponent<MetaDataComponent>(Owner).EntityName;
    }

    private string? Description(ImageVisualsComponent component)
    {
        return component.Description is { } key && _loc.TryGetString(key, out var description) ? description : null;
    }

    private void OnCultureChanged(CultureInfo previous, CultureInfo current)
    {
        if (_window == null || !EntMan.TryGetComponent<ImageVisualsComponent>(Owner, out var component))
            return;

        _window.SetMetadata(Title(component), Description(component));
        if (_error != ImageVisualsError.None)
            _window.ShowError(ErrorMessage(_error));
    }

    private void SetError(ImageVisualsError error)
    {
        _error = error;
        // A missing event upload is expected while its transfer is still in progress.
        _logs.GetSawmill("image-visuals").Debug("Cannot display image for {Owner} ({Reason})", Owner, error);
        _window?.ShowError(ErrorMessage(error));
    }

    private static string ErrorMessage(ImageVisualsError error) => error switch
    {
        ImageVisualsError.Path => Loc.GetString("os-image-visuals-error-path"),
        ImageVisualsError.Format => Loc.GetString("os-image-visuals-error-format"),
        ImageVisualsError.Missing => Loc.GetString("os-image-visuals-error-missing"),
        ImageVisualsError.FileSize => Loc.GetString("os-image-visuals-error-file"),
        ImageVisualsError.Dimensions => Loc.GetString("os-image-visuals-error-dimensions"),
        ImageVisualsError.Busy => Loc.GetString("os-image-visuals-error-busy"),
        _ => Loc.GetString("os-image-visuals-error-corrupt"),
    };

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _localization.CultureChanged -= OnCultureChanged;
            _window = null;
            _resource?.Release();
            _resource = null;
        }

        base.Dispose(disposing);
    }
}
