using Content.Arcane.Client.IoC;
using Content.Arcane.Client.JoinQueue;
using Content.Arcane.Client.Serialization;
using Content.Arcane.Shared.Photography;
using Content.Client.Resources;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Client.UserInterface.RichText;
using Robust.Shared.ContentPack;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace Content.Arcane.Client.Entry;

public sealed class EntryPoint : GameClient
{
    private JoinQueueManager? _queue;
    private FontTagHijackHolder? _fontTags;
    private FontTagHijack? _previousFontTagHijack;
    private readonly Dictionary<(string Id, int Size), Font> _speechFontFallbacks = new();

    public override void PreInit()
    {
        Dependencies.Register<JoinQueueManager>();
        ClientContentIoC.Register(Dependencies);
    }

    public override void Init()
    {
        base.Init();
        Dependencies.Resolve<IPrototypeManager>().RegisterIgnore("achievement");
        Dependencies.Resolve<IPrototypeManager>().RegisterIgnore("secretPlusChaos");

        Dependencies.BuildGraph();
    }

    public override void PostInit()
    {
        base.PostInit();
        Dependencies.Resolve<INetManager>().RegisterNetMessage<ScenePhotoUploadMessage>();

        _queue = Dependencies.Resolve<JoinQueueManager>();
        _queue.Initialize();
        ConfigureSpeechFontFallbacks();

        new ComponentCopyWarmup().Run();
    }

    private void ConfigureSpeechFontFallbacks()
    {
        var fontTags = Dependencies.Resolve<FontTagHijackHolder>();
        var prototypes = Dependencies.Resolve<IPrototypeManager>();
        var resources = Dependencies.Resolve<IResourceCache>();
        var previous = fontTags.Hijack;
        _fontTags = fontTags;
        _previousFontTagHijack = previous;

        fontTags.Hijack = (id, size) =>
        {
            var fallback = id.Id switch
            {
                "LDFComicSans" => "/Fonts/NotoSans/NotoSans-Regular.ttf",
                "LDFComicSansBold" => "/Fonts/NotoSans/NotoSans-Bold.ttf",
                _ => null,
            };

            // Keep Comic Sans styling for supported glyphs; bundled Comic Sans has no Cyrillic.
            if (fallback is not null && prototypes.TryIndex(id, out var primary))
            {
                var key = (id.Id, size);
                if (!_speechFontFallbacks.TryGetValue(key, out var font))
                {
                    font = resources.GetFont(new[] { primary.Path, new ResPath(fallback) }, size);
                    _speechFontFallbacks[key] = font;
                }

                return font;
            }

            return previous?.Invoke(id, size);
        };
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (_fontTags is not null)
            {
                _fontTags.Hijack = _previousFontTagHijack;
                _fontTags = null;
            }

            _previousFontTagHijack = null;
            _speechFontFallbacks.Clear();
            _queue?.Shutdown();
        }
        base.Dispose(disposing);
    }
}
