#nullable enable
using System.Linq;
using Content.OpenSpace.Shared.Polls;

namespace Content.IntegrationTests.Tests._OpenSpace;

public sealed class PollEditorValidationTest
{
    private static readonly DateTime Now = new(2031, 2, 3, 12, 0, 0, DateTimeKind.Utc);

    [TestCase("")]
    [TestCase("   ")]
    [TestCase(null)]
    public void QuestionIsRequired(string? title)
    {
        Assert.That(PollEditorValidation.Validate(title, "", ["A", "B"], null, Now), Is.Not.Null);
    }

    [Test]
    public void ValidatesEachAnswerWithoutSilentlyDroppingDuplicatesOrBlanks()
    {
        foreach (var options in new string[]?[]
                 {
                     null, [], ["One"], ["One", ""], ["One", " \t "],
                     [" North   gate", "north gate "], ["North\tgate", "NORTH GATE"],
                 })
        {
            Assert.That(PollEditorValidation.Validate("Question", "", options, null, Now), Is.Not.Null);
        }

        Assert.That(PollEditorValidation.Validate("Question", "", ["North gate", "South gate"], null, Now), Is.Null);
    }

    [Test]
    public void LimitsAreInclusiveAndEnforcedIndependently()
    {
        var title = new string('t', PollEditorValidation.MaxTitleLength);
        var description = new string('d', PollEditorValidation.MaxDescriptionLength);
        var options = Enumerable.Range(1, PollEditorValidation.MaxOptions).Select(i => $"Answer {i}").ToArray();
        options[0] = new string('a', PollEditorValidation.MaxOptionLength);

        Assert.Multiple(() =>
        {
            Assert.That(PollEditorValidation.Validate(title, description, options, null, Now), Is.Null);
            Assert.That(PollEditorValidation.Validate(title + "!", description, options, null, Now), Is.Not.Null);
            Assert.That(PollEditorValidation.Validate(title, description + "!", options, null, Now), Is.Not.Null);
            Assert.That(PollEditorValidation.Validate(title, description, [.. options, "Another"], null, Now), Is.Not.Null);
            Assert.That(PollEditorValidation.Validate(title, description, [options[0] + "!", "B"], null, Now), Is.Not.Null);
        });
    }

    [Test]
    public void OnlyTheDescriptionCanContainMultipleLines()
    {
        Assert.Multiple(() =>
        {
            Assert.That(PollEditorValidation.Validate("Вопрос", "Первая строка\nВторая строка", ["Да", "Нет"], null, Now), Is.Null);
            Assert.That(PollEditorValidation.Validate("Line\nTwo", "", ["A", "B"], null, Now), Is.Not.Null);
            Assert.That(PollEditorValidation.Validate("Question", "", ["Line\nTwo", "B"], null, Now), Is.Not.Null);
            Assert.That(PollEditorValidation.Validate("Question", null, ["A", "B"], null, Now), Is.Not.Null);
        });
    }

    [Test]
    public void RejectsNonUtcDeadlines()
    {
        var unspecified = DateTime.SpecifyKind(Now.AddDays(1), DateTimeKind.Unspecified);
        Assert.That(PollEditorValidation.Validate("Question", "", ["A", "B"], unspecified, Now), Is.Not.Null);
    }

    [Test]
    public void AllowsNoExpiryOrFutureExpiryButNotAnAlreadyEndedPoll()
    {
        string? Check(DateTime? expires) => PollEditorValidation.Validate("Question", "", ["A", "B"], expires, Now);

        Assert.Multiple(() =>
        {
            Assert.That(Check(null), Is.Null);
            Assert.That(Check(Now.AddDays(1)), Is.Null);
            Assert.That(Check(Now), Is.Not.Null);
            Assert.That(Check(Now.AddSeconds(-1)), Is.Not.Null);
        });
    }
}
