using Content.Arcane.Common.CCVar;
using Content.Arcane.Shared.EnvironmentThemes;
using Robust.Shared.Configuration;

namespace Content.Arcane.Client.EnvironmentThemes;

public sealed partial class EnvironmentThemeSystem
{
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IClientNetManager _net = default!;

    private string _clientEnvironment = ArcaneCVars.EnvThemeClientEnvironment.DefaultValue;
    private string _clientAirlock = ArcaneCVars.EnvThemeClientAirlock.DefaultValue;
    private ProtoId<EnvironmentThemePrototype>? _receivedServerEnvironment;
    private ProtoId<AirlockThemePrototype>? _receivedServerAirlock;

    public ProtoId<EnvironmentThemePrototype> ServerEnvironmentTheme { get; private set; }
    public ProtoId<AirlockThemePrototype> ServerAirlockTheme { get; private set; }
    public EnvironmentThemePolicy ActivePolicy { get; private set; } = EnvironmentThemePolicy.Force;
    public int ServerRoundGeneration { get; private set; }

    private void InitializeServerState()
    {
        (ServerEnvironmentTheme, ServerAirlockTheme) = ResolveServerThemePair();
        SubscribeNetworkEvent<EnvironmentThemeStateEvent>(OnServerThemeState);
        _net.Disconnect += OnDisconnected;
        Subs.CVar(_cfg, ArcaneCVars.EnvThemeClientEnvironment, value =>
        {
            _clientEnvironment = value;
            RecomputeEffectiveTheme();
        }, true);
        Subs.CVar(_cfg, ArcaneCVars.EnvThemeClientAirlock, value =>
        {
            _clientAirlock = value;
            RecomputeEffectiveTheme();
        }, true);
    }

    private void ShutdownServerState()
    {
        _net.Disconnect -= OnDisconnected;
    }

    private void OnServerThemeState(EnvironmentThemeStateEvent args)
    {
        _receivedServerEnvironment = args.EnvironmentTheme;
        _receivedServerAirlock = args.AirlockTheme;
        var pair = ResolveServerThemePair();
        var changed = ActivePolicy != args.Policy || ServerEnvironmentTheme != pair.Environment || ServerAirlockTheme != pair.Airlock;
        var previous = (EnvironmentTheme, AirlockTheme);
        (ServerEnvironmentTheme, ServerAirlockTheme) = pair;
        ActivePolicy = args.Policy;
        ServerRoundGeneration = args.RoundGeneration;
        RecomputeEffectiveTheme();
        // ApplyTheme already notifies when visuals change. Policy and server labels also need a refresh
        // when a personal preference keeps the effective local pair unchanged.
        if (changed && previous == (EnvironmentTheme, AirlockTheme))
            OnStateChanged?.Invoke();
    }

    private void OnDisconnected(object? sender, NetDisconnectedArgs args)
    {
        var pair = EnvironmentThemeResolver.ResolveEffectivePair(_prototypes, null, null);
        OnServerThemeState(new(pair.Environment, pair.Airlock, EnvironmentThemePolicy.Force, 0));
    }

    private (ProtoId<EnvironmentThemePrototype> Environment, ProtoId<AirlockThemePrototype> Airlock) ResolveServerThemePair()
    {
        return EnvironmentThemeResolver.ResolveEffectivePair(_prototypes,
            _receivedServerEnvironment?.Id, _receivedServerAirlock?.Id);
    }

    /// <summary>
    /// Applies the server policy to archived local preferences without changing those preferences.
    /// </summary>
    public void RecomputeEffectiveTheme()
    {
        var pair = ResolveEffectiveTheme();
        ApplyTheme(pair.Environment.Id, pair.Airlock.Id);
    }

    private (ProtoId<EnvironmentThemePrototype> Environment, ProtoId<AirlockThemePrototype> Airlock) ResolveEffectiveTheme()
    {
        if (ActivePolicy == EnvironmentThemePolicy.Force)
            return (ServerEnvironmentTheme, ServerAirlockTheme);

        var environment = _clientEnvironment == ArcaneCVars.EnvThemeClientEnvironment.DefaultValue
            ? ServerEnvironmentTheme.Id
            : _clientEnvironment;
        var airlock = _clientAirlock == ArcaneCVars.EnvThemeClientAirlock.DefaultValue
            ? environment == ServerEnvironmentTheme.Id ? ServerAirlockTheme.Id : null
            : _clientAirlock;
        return EnvironmentThemeResolver.ResolveEffectivePair(_prototypes, environment, airlock);
    }
}
