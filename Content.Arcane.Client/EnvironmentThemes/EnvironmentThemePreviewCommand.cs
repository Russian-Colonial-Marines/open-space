using Content.Arcane.Shared.EnvironmentThemes;
using Robust.Shared.Console;

namespace Content.Arcane.Client.EnvironmentThemes;

/// <summary>
/// Previews an environment locally unless the connected server enforces its own theme.
/// </summary>
public sealed partial class EnvironmentThemePreviewCommand : IConsoleCommand
{
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IClientNetManager _net = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private ILocalizationManager _localization = default!;

    public string Command => "envtheme_preview";
    public string Description => _localization.GetString("cmd-envtheme-preview-desc");
    public string Help => _localization.GetString("cmd-envtheme-preview-help");

    public void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (args.Length is not (1 or 2))
        {
            shell.WriteError(Help);
            return;
        }

        var themes = _entities.System<EnvironmentThemeSystem>();
        if (_net.ServerChannel is { IsConnected: true } && themes.ActivePolicy == EnvironmentThemePolicy.Force)
        {
            var name = _prototypes.Index(themes.ServerEnvironmentTheme).Name;
            shell.WriteError(_localization.GetString("ui-options-environment-theme-forced", ("theme", _localization.GetString(name))));
            return;
        }

        themes.ApplyTheme(args[0], args.Length == 2 ? args[1] : null);
        shell.WriteLine($"{themes.EnvironmentTheme.Id} / {themes.AirlockTheme.Id}");
    }
}
