using Content.Arcane.Client.Options.UI;
using Content.Arcane.Client.Options.UI.Tabs;
using Content.Client.Options.UI;
using Content.Client.Options.UI.Tabs;
using JetBrains.Annotations;
using Robust.Client.UserInterface.Controllers;

namespace Content.Arcane.Client.Options;

/// <summary>
/// Adds customization and environment graphics options before settings can open from the main menu.
/// </summary>
[UsedImplicitly]
public sealed class CustomizationUIController : UIController
{
    // Register the static hooks once even when test clients start in parallel.
    static CustomizationUIController()
    {
        OptionsMenu.ConfigureExtensions += ConfigureOptions;
    }

    private static void ConfigureOptions(OptionsMenu menu)
    {
        var tab = new CustomizationTab();
        menu.Tabs.AddChild(tab);
        Robust.Client.UserInterface.Controls.TabContainer.SetTabTitle(tab, Loc.GetString("ui-options-tab-customization"));
        menu.ReloadExtensionLocalization += () =>
        {
            Robust.Client.UserInterface.Controls.TabContainer.SetTabTitle(tab, Loc.GetString("ui-options-tab-customization"));
            tab.ReloadLocalization();
        };
        menu.ReloadExtensions += tab.Control.ReloadValues;

        foreach (var child in menu.Tabs.Children)
        {
            if (child is not GraphicsTab graphics)
                continue;

            var environment = new EnvironmentThemeOptions();
            environment.Configure(graphics.Control);
            graphics.AdditionalOptions.AddChild(environment);
            menu.ReloadExtensionLocalization += environment.ReloadLocalization;
            break;
        }
    }
}
