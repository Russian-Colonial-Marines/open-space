using Content.Arcane.Client.NanoGallery;
using System.Numerics;
using System;
using System.Collections.Generic;
using System.Linq;
using Content.Arcane.Shared.NanoGallery;
using Content.Arcane.Shared.PdaMessenger;
using Content.Shared.CartridgeLoader.Cartridges;
using NUnit.Framework;
using Robust.Shared.GameObjects;

namespace Content.Tests.Shared._Arcane.Pda;

[TestFixture]
[Parallelizable(ParallelScope.All)]
public sealed class PdaMessengerAndTaskTest
{
    [Test]
    public void MessengerBackfillKeepsUniqueMessagesInOrder()
    {
        var conversation = new PdaMessengerConversation { Id = "A:B" };
        var first = new PdaMessengerMessage(1, "A", "first", TimeSpan.Zero);
        var latest = new PdaMessengerMessage(2, "B", "latest", TimeSpan.Zero);
        conversation.AddMessage(latest, cap: 2);
        conversation.MergeMessages(new List<PdaMessengerMessage> { first, latest }, cap: 2);
        Assert.That(conversation.Messages.Select(message => message.Id), Is.EqualTo(new[] { 1, 2 }));
    }

    [Test]
    public void MessengerStationSnapshotsOnlyReplaceTheirOwnDirectMessages()
    {
        var port = new NetEntity(1);
        var outpost = new NetEntity(2);
        var old = new PdaMessengerMessage(1, "A", "archive", TimeSpan.Zero);
        var toDelete = new PdaMessengerMessage(2, "B", "delete on port", TimeSpan.Zero);
        var legacy = new PdaMessengerMessage(3, "A", "unattributed", TimeSpan.Zero);
        var toAdopt = new PdaMessengerMessage(4, "A", "adopt on outpost", TimeSpan.Zero);
        var conversation = new PdaMessengerConversation
        {
            SyncStation = port,
            Revision = 1,
            Messages = new() { old with { SourceStation = port }, toDelete with { SourceStation = port }, legacy, toAdopt },
        };

        // The same revision number on another station is not a delta from the prior station.
        conversation.MergeStationHistory(new PdaMessengerConversation
        {
            Revision = 1,
            Messages = new() { toAdopt with { Text = "outpost edit" } },
        }, outpost, cap: 8);

        Assert.That(conversation.Messages.Select(post => post.Id), Is.EqualTo(new[] { 1, 2, 3, 4 }));
        Assert.That(conversation.Messages[2].SourceStation, Is.Null);
        Assert.That(conversation.Messages[3].SourceStation, Is.EqualTo(outpost));
        Assert.That(conversation.Messages[3].Text, Is.EqualTo("outpost edit"));

        // A live refresh must remove port's deletion without erasing the outpost or unknown archive.
        conversation.MergeStationHistory(new PdaMessengerConversation
        {
            Revision = 2,
            Messages = new() { old with { Text = "port edit" } },
        }, port, cap: 8, authoritative: true);

        Assert.That(conversation.Messages.Select(post => post.Id), Is.EqualTo(new[] { 1, 3, 4 }));
        Assert.That(conversation.Messages[0].Text, Is.EqualTo("port edit"));
        Assert.That(conversation.Messages[2].Text, Is.EqualTo("outpost edit"));
    }

    [Test]
    public void MessengerGroupChangesAreBoundToMemberThreadAndAuthor()
    {
        var thread = new PdaMessengerConversation
        {
            Id = "group:42",
            IsGroup = true,
            Participants = new() { new("A", "Alice", null), new("B", "Bob", null) },
        };
        thread.AddMessage(new PdaMessengerMessage(5, "A", "first", TimeSpan.Zero), 2);
        var edit = new PdaMessengerCommand(PdaMessengerAction.Edit, thread.Id, 5, "new");
        var delete = edit with { Action = PdaMessengerAction.Delete };
        var pin = edit with { Action = PdaMessengerAction.Pin };
        var react = edit with { Action = PdaMessengerAction.React };

        Assert.That(thread.TryChange("C", pin, 100), Is.False);
        Assert.That(thread.TryChange("B", edit, 100), Is.False);
        Assert.That(thread.TryChange("B", delete, 100), Is.False);
        Assert.That(thread.TryChange("A", edit with { ConversationId = "group:2" }, 100), Is.False);
        Assert.That(thread.TryChange("A", edit, 2), Is.False);
        Assert.That(thread.TryChange("A", react with { Reaction = byte.MaxValue }, 100), Is.False);
        Assert.That(thread.Revision, Is.Zero);

        Assert.That(thread.TryChange("B", pin, 100), Is.True);
        Assert.That(thread.TryChange("A", edit, 100), Is.True);
        Assert.That(thread.Messages.Single().Text, Is.EqualTo("new"));
        Assert.That(thread.MarkRead("A"), Is.False);
        Assert.That(thread.MarkRead("B"), Is.True);
        Assert.That(thread.TryChange("B", react, 100), Is.True);
        var snapshot = thread.Snapshot();
        Assert.That(thread.TryChange("B", react, 100), Is.True);
        Assert.That(thread.Messages.Single().Reactions, Is.Null);
        Assert.That(snapshot.Messages.Single().Reactions!.Keys, Does.Contain("B"));
        Assert.That(thread.TryChange("A", delete, 100), Is.True);
        Assert.That(thread.PinnedMessageId, Is.Null);
        Assert.That(thread.Messages, Is.Empty);
        Assert.That(snapshot.Messages, Has.Count.EqualTo(1));
    }

    [Test]
    public void MessengerGroupIconCatalogKeepsItsSerializedValues()
    {
        Assert.That((byte) PdaMessengerGroupIcon.Cargo, Is.EqualTo(1));
        Assert.That((byte) PdaMessengerGroupIcon.Telecoms, Is.EqualTo(8));
        Assert.That((byte) PdaMessengerGroupIcon.PizzaBox, Is.EqualTo(24));
    }

    [Test]
    public void MessengerGroupTitleAndHistoryAreBounded()
    {
        Assert.That(PdaMessengerConversation.TryTitle("   ", out _), Is.False);
        Assert.That(PdaMessengerConversation.TryTitle("two\nlines", out _), Is.False);
        Assert.That(PdaMessengerConversation.TryTitle(new string('x', PdaMessengerConversation.MaxTitleLength + 1), out _), Is.False);
        Assert.That(PdaMessengerConversation.TryTitle("  Cargo  ", out var title), Is.True);
        Assert.That(title, Is.EqualTo("Cargo"));
        var thread = new PdaMessengerConversation { PinnedMessageId = 1 };
        thread.AddMessage(new PdaMessengerMessage(1, "A", "one", TimeSpan.Zero), 1);
        thread.AddMessage(new PdaMessengerMessage(2, "B", "two", TimeSpan.Zero), 1);
        Assert.That(thread.PinnedMessageId, Is.Null);
    }

    [Test]
    public void NanoTaskStagePreservesLegacyDoneFlag()
    {
        var task = new NanoTaskItem("Check APC", "Eng", false, NanoTaskPriority.High, NanoTaskStage.InProgress);
        Assert.That(task.Clone().Stage, Is.EqualTo(NanoTaskStage.InProgress));
        Assert.That(task.IsTaskDone, Is.False);
    }
    [Test]
    public void GalleryMonthSectionsUseTheSavedDateAndKeepUndatedEntries()
    {
        var old = new PdaMediaEntry(Guid.NewGuid(), "Previous month", PdaMediaSourceKind.Canvas,
            1, 1, TimeSpan.Zero, new DateTime(2765, 11, 30));
        var first = old with { ImageId = Guid.NewGuid(), SavedOn = new DateTime(2765, 12, 1) };
        var second = old with { ImageId = Guid.NewGuid(), SavedOn = new DateTime(2765, 12, 16) };
        var undated = old with { ImageId = Guid.NewGuid(), SavedOn = null };
        var sections = NanoGalleryMosaic.Sections(new[] { old, first, undated, second }).ToArray();

        Assert.That(sections.Select(section => section.Key),
            Is.EqualTo(new DateTime?[] { new DateTime(2765, 12, 1), new DateTime(2765, 11, 1), null }));
        Assert.That(sections[0].Select(entry => entry.ImageId), Is.EqualTo(new[] { first.ImageId, second.ImageId }));
        Assert.That(sections[2].Single().ImageId, Is.EqualTo(undated.ImageId));
    }

    [Test]
    public void GalleryUsesSquareTilesWithAConsistentGutter()
    {
        foreach (var (width, expectedColumns) in new[] { (300, 2), (470, 3), (620, 4) })
        {
            var (columns, side) = NanoGalleryMosaic.TileMetrics(width);
            Assert.That(columns, Is.EqualTo(expectedColumns));
            Assert.That(columns * side + (columns - 1) * 3, Is.EqualTo(width).Within(0.01));
        }
    }

    [Test]
    public void MediaFitPreservesAspectAndPanStopsAtImageEdges()
    {
        var viewport = new Vector2(340, 220);
        var fit = PdaMediaZoomViewport.FitImage(viewport, new Vector2(120, 60));
        Assert.That(fit, Is.EqualTo(new Vector2(340, 170)));
        Assert.That(PdaMediaZoomViewport.ClampPan(viewport, fit, new Vector2(100, 100)), Is.EqualTo(Vector2.Zero));
        Assert.That(PdaMediaZoomViewport.ClampPan(viewport, fit * 2, new Vector2(1000, -1000)),
            Is.EqualTo(new Vector2(170, -60)));
    }

}
