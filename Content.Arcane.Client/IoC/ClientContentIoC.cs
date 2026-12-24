using Content.Arcane.Client.DiscordRoles;
using Content.Arcane.Client.Sponsor;
using Content.Arcane.Common.DiscordRoles;
using Content.Arcane.Common.Sponsors;
using Content.Arcane.Shared.DiscordRoles;

namespace Content.Arcane.Client.IoC;

internal static class ClientContentIoC
{
    internal static void Register(IDependencyCollection instance)
    {
        instance.Register<DiscordRoleManager>();
        instance.Register<ISharedDiscordRoleManager, DiscordRoleManager>();
        instance.Register<IJobPlaytimeUnlock, DiscordRoleManager>();
        instance.Register<ISharedSponsorsManager, DiscordRoleSponsorsManager>();
        instance.Register<ISponsorWindowCreator, DiscordRoleSponsorsManager>();
    }
}
