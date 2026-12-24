// Arcane-Start
using System.Threading.Tasks;
using System.Linq;
using Content.Server.Chat.Managers;
using Content.Server.Database;
using Content.Shared.Preferences;
using Content.Shared.Traits;
using Robust.Shared.Localization;
using Robust.Shared.Network;
using Robust.Shared.Player;
using Content.Arcane.Common.Sponsors;

namespace Content.Server.Preferences.Managers;

public sealed partial class ServerPreferencesManager
{
    [Dependency] private IChatManager _profileChat = default!;

    private sealed record ProfileSaveSnapshot(int Slot, ProfileEditBaseline Baseline);

    private void CaptureEditorBaselines(PlayerPrefData data, Guid retainedToken)
    {
        var previous = data.CurrentTokens.Values.ToHashSet();
        foreach (var token in data.Baselines.Keys.ToArray())
        {
            if (token != retainedToken && !previous.Contains(token))
            {
                data.Baselines.Remove(token);
                data.ConsumedSaveTokens.Remove(token);
            }
        }

        var current = new Dictionary<int, Guid>();
        foreach (var (slot, profile) in data.Prefs!.Characters)
        {
            if (!data.StoredProfiles.TryGetValue(slot, out var stored))
                continue;
            var baseline = _db.CreateProfileEditBaseline(stored, profile, ConvertProfiles(stored), slot, data.StoredVersions.GetValueOrDefault(slot));
            if (data.CurrentTokens.TryGetValue(slot, out var earlier) && !data.ConsumedSaveTokens.Contains(earlier)
                && data.Baselines.TryGetValue(earlier, out var snapshot) && snapshot.Baseline.Stored.Id == stored.Id
                && snapshot.Baseline.Version == baseline.Version
                && ProfileEditMerger.StoredMatches(snapshot.Baseline.Stored, baseline.Stored)
                && ProfileEditMerger.StoredMatches(snapshot.Baseline.Presented, baseline.Presented))
            {
                current.Add(slot, earlier);
                continue;
            }

            var token = Guid.NewGuid();
            data.Baselines.Add(token, new ProfileSaveSnapshot(slot, baseline));
            current.Add(slot, token);
        }

        data.CurrentTokens = current;
    }

    private void SendEditorPreferences(ICommonSession session, PlayerPrefData data,
        int acknowledgedProfileSlot = -1, bool acknowledgedProfileSaved = false)
    {
        var message = new MsgPreferencesAndSettings
        {
            Preferences = data.Prefs!,
            Settings = new GameSettings { MaxCharacterSlots = GetMaxUserCharacterSlots(session.UserId) },
            ProfileSaveTokens = new Dictionary<int, Guid>(data.CurrentTokens),
            AcknowledgedProfileSlot = acknowledgedProfileSlot,
            AcknowledgedProfileSaved = acknowledgedProfileSaved,
        };
        _netManager.ServerSendMessage(message, session.Channel);
    }

    private async Task SetProfileWithBaselineAsync(NetUserId userId, int slot, HumanoidCharacterProfile profile, Guid? requestedToken)
    {
        if (!_cachedPlayerPrefs.TryGetValue(userId, out var data) || !data.PrefsLoaded
            || slot < 0)
            return;

        await data.SaveLock.WaitAsync();
        try
        {
            if (!_cachedPlayerPrefs.TryGetValue(userId, out var attached) || attached != data
                || !_playerManager.TryGetSessionById(userId, out var session))
                return;
            if (slot >= GetMaxUserCharacterSlots(userId))
            {
                SendEditorPreferences(session, data, requestedToken.HasValue ? slot : -1);
                _profileChat.DispatchServerMessage(session, Loc.GetString("profile-save-concurrent-edit"));
                return;
            }

            var prior = data.Prefs!;
            var validated = profile.Validated(session, _dependencies, SponsorPrototypes.Get(session, _dependencies));
            if (!ShouldStorePrefs(session.Channel.AuthType))
            {
                var prefs = data.Prefs!;
                var characters = new Dictionary<int, HumanoidCharacterProfile>(prefs.Characters) { [slot] = validated };
                data.Prefs = new PlayerPreferences(characters, prefs.SelectedCharacterIndex, prefs.AdminOOCColor, prefs.ConstructionFavorites);
                SendEditorPreferences(session, data, requestedToken.HasValue ? slot : -1, true);
                return;
            }

            var token = requestedToken ?? data.CurrentTokens.GetValueOrDefault(slot);
            ProfileEditBaseline? baseline = null;
            var recognized = token == Guid.Empty && !data.StoredProfiles.ContainsKey(slot);
            if (data.Baselines.TryGetValue(token, out var snapshot) && snapshot.Slot == slot)
            {
                baseline = snapshot.Baseline;
                recognized = true;
            }
            // A second local save using a consumed basis must not look like an unchanged edit.
            var outcome = !recognized
                ? ProfileSaveOutcome.Conflict
                : data.ConsumedSaveTokens.Contains(token)
                    ? prior.Characters.TryGetValue(slot, out var cached) && cached.MemberwiseEquals(validated)
                        ? ProfileSaveOutcome.Unchanged
                        : ProfileSaveOutcome.Conflict
                    : await _db.TrySaveCharacterSlotAsync(userId, validated, slot, baseline, ConvertProfiles,
                        CaptureTraitBudget(baseline, validated));
            var accepted = outcome != ProfileSaveOutcome.Conflict;
            if (outcome == ProfileSaveOutcome.Saved && token != Guid.Empty)
                data.ConsumedSaveTokens.Add(token);

            var editing = await RefreshCommittedPreferencesAsync(userId);
            if (!_cachedPlayerPrefs.TryGetValue(userId, out attached) || attached != data
                || !_playerManager.TryGetSessionById(userId, out var currentSession) || currentSession != session)
                return;
            if (editing == null)
            {
                SendEditorPreferences(session, data, requestedToken.HasValue ? slot : -1);
                _profileChat.DispatchServerMessage(session, Loc.GetString("profile-save-refresh-failed"));
                return;
            }

            data.Prefs = MergePreferencesRefresh(session, editing, prior, data.Prefs!);
            data.StoredProfiles = editing.Preferences.Profiles.ToDictionary(stored => stored.Slot);
            data.StoredVersions = editing.Versions;
            CaptureEditorBaselines(data, recognized ? token : Guid.Empty);
            SendEditorPreferences(session, data, requestedToken.HasValue ? slot : -1, accepted);
            if (!accepted)
            {
                _profileChat.DispatchServerMessage(session, Loc.GetString("profile-save-concurrent-edit"));
            }
        }
        finally
        {
            data.SaveLock.Release();
        }
    }

    private Func<Profile, bool>? CaptureTraitBudget(ProfileEditBaseline? baseline, HumanoidCharacterProfile proposed)
    {
        if (baseline is null)
            return null;

        var changed = baseline.Presented.Traits.Select(trait => trait.TraitName).ToHashSet();
        changed.SymmetricExceptWith(proposed.TraitPreferences.Select(id => id.Id));
        var speciesChanged = baseline.Presented.Species != proposed.Species.Id;
        if (changed.Count == 0 && !speciesChanged)
            return null;

        // A concurrent edit can change the merged species. Snapshot the limits before the database callback.
        var edited = new HashSet<string>();
        foreach (var id in changed)
        {
            if (_prototypeManager.TryIndex<TraitPrototype>(id, out var trait) && trait.Category is { } categoryId)
                edited.Add(categoryId.Id);
        }

        var categories = new Dictionary<string, (int? Default, Dictionary<string, int> Overrides)>();
        foreach (var category in _prototypeManager.EnumeratePrototypes<TraitCategoryPrototype>())
        {
            var overrides = category.MaxTraitPointsBySpecies;
            if (edited.Contains(category.ID) || speciesChanged && overrides.Count > 0)
                categories[category.ID] = (category.MaxTraitPoints, overrides.ToDictionary(pair => pair.Key.Id, pair => pair.Value));
        }
        if (categories.Count == 0)
            return null;

        var costs = new Dictionary<string, (string Category, int Points)>();
        foreach (var trait in _prototypeManager.EnumeratePrototypes<TraitPrototype>())
        {
            if (trait.Category is { } category && categories.ContainsKey(category.Id))
                costs[trait.ID] = (category.Id, trait.Cost);
        }

        return profile =>
        {
            var totals = new Dictionary<string, long>();
            foreach (var row in profile.Traits)
            {
                if (costs.TryGetValue(row.TraitName, out var cost))
                    totals[cost.Category] = totals.GetValueOrDefault(cost.Category) + cost.Points;
            }

            foreach (var (id, total) in totals)
            {
                var (fallback, overrides) = categories[id];
                var limit = overrides.TryGetValue(profile.Species, out var value) ? value : fallback;
                if (limit is >= 0 && total > limit)
                    return false;
            }

            return true;
        };
    }

    private PlayerPreferences MergePreferencesRefresh(ICommonSession session, ProfileEditingData editing,
        PlayerPreferences prior, PlayerPreferences latest)
    {
        var refreshed = SanitizePreferences(session, ConvertPreferences(editing.Preferences), _dependencies);
        var selected = latest.SelectedCharacterIndex != prior.SelectedCharacterIndex
                       && refreshed.Characters.ContainsKey(latest.SelectedCharacterIndex)
            ? latest.SelectedCharacterIndex
            : refreshed.SelectedCharacterIndex;
        var favorites = ReferenceEquals(latest.ConstructionFavorites, prior.ConstructionFavorites)
            ? refreshed.ConstructionFavorites
            : latest.ConstructionFavorites;
        return new PlayerPreferences(refreshed.Characters, selected, refreshed.AdminOOCColor, favorites);
    }

    private async Task<ProfileEditingData?> RefreshCommittedPreferencesAsync(NetUserId userId)
    {
        // Retry only the read: the preceding write may already have committed.
        try
        {
            return await _db.GetProfileEditingDataAsync(userId);
        }
        catch (Exception exception)
        {
            _sawmill.Warning($"Could not refresh preferences for {userId}; retrying the read: {exception.Message}");
            try
            {
                return await _db.GetProfileEditingDataAsync(userId);
            }
            catch (Exception retryException)
            {
                _sawmill.Error($"Could not refresh preferences for {userId}: {retryException}");
                return null;
            }
        }
    }

    private async Task DeleteProfileAsync(NetUserId userId, int slot, Guid token)
    {
        if (!_cachedPlayerPrefs.TryGetValue(userId, out var data) || !data.PrefsLoaded
            || slot < 0 || slot >= GetMaxUserCharacterSlots(userId))
            return;
        await data.SaveLock.WaitAsync();
        try
        {
            if (!_cachedPlayerPrefs.TryGetValue(userId, out var attached) || attached != data
                || slot >= GetMaxUserCharacterSlots(userId))
                return;
            var session = _playerManager.GetSessionById(userId);
            var prior = data.Prefs!;
            if (!ShouldStorePrefs(session.Channel.AuthType))
            {
                var prefs = data.Prefs!;
                if (!prefs.Characters.ContainsKey(slot) || prefs.Characters.Count <= 1)
                    return;
                var selected = prefs.SelectedCharacterIndex == slot
                    ? prefs.Characters.Keys.First(index => index != slot)
                    : prefs.SelectedCharacterIndex;
                var characters = new Dictionary<int, HumanoidCharacterProfile>(prefs.Characters);
                characters.Remove(slot);
                data.Prefs = new PlayerPreferences(characters, selected, prefs.AdminOOCColor, prefs.ConstructionFavorites);
                SendEditorPreferences(session, data);
                return;
            }

            var recognized = data.Baselines.TryGetValue(token, out var snapshot) && snapshot.Slot == slot;
            var outcome = recognized
                ? await _db.TryDeleteCharacterSlotAsync(userId, slot, snapshot!.Baseline)
                : ProfileSaveOutcome.Conflict;
            var editing = await RefreshCommittedPreferencesAsync(userId);
            if (!_cachedPlayerPrefs.TryGetValue(userId, out attached) || attached != data
                || !_playerManager.TryGetSessionById(userId, out var currentSession) || currentSession != session)
                return;
            if (editing == null)
            {
                SendEditorPreferences(session, data);
                _profileChat.DispatchServerMessage(session, Loc.GetString("profile-save-refresh-failed"));
                return;
            }
            data.Prefs = MergePreferencesRefresh(session, editing, prior, data.Prefs!);
            data.StoredProfiles = editing.Preferences.Profiles.ToDictionary(profile => profile.Slot);
            data.StoredVersions = editing.Versions;
            CaptureEditorBaselines(data, recognized ? token : Guid.Empty);
            SendEditorPreferences(session, data);
            if (outcome == ProfileSaveOutcome.Conflict)
                _profileChat.DispatchServerMessage(session, Loc.GetString("profile-save-concurrent-edit"));
        }
        finally
        {
            data.SaveLock.Release();
        }
    }
}
// Arcane-End
