using San9.Content.Interface;
using San9.Importer.San9PkTc101.Interface;

namespace San9.Importer.San9PkTc101.Tests;

public sealed class DecisionPresentationCompilerTests
{
    [Fact]
    public void TrainingUsesLessonTimingAndDedicatedNavalAndMagicEffects()
    {
        var demos = TrainingPresentationCompiler.Demonstrations(effect => Enumerable.Range(0, 4)
            .Select(frame => new BattleSprite($"{effect}-{frame}", 1, 100, Sound: "effect")).ToArray());
        Assert.Equal(31, demos.Length);
        Assert.Equal(17, demos.Count(d => d.Frames.Length > 0));
        foreach (var (position, effect) in new[] { (0, 0), (12, 14), (13, 13), (14, 15), (26, 17), (30, 18) })
        {
            var frames = demos[position].Frames;
            Assert.Equal($"{effect}-0", frames[0].Asset);
            Assert.Equal($"{effect}-3", frames[^1].Asset);
            Assert.Equal(1000, frames.Sum(frame => frame.FrameMilliseconds));
            Assert.Equal("effect", Assert.Single(frames, frame => frame.Sound != null).Sound);
            Assert.True(frames[^1].Opacity < frames[^2].Opacity);
        }
        Assert.Equal("training-siege", demos[15].Illustration);
        Assert.Equal("training-intellect", demos[19].Illustration);
        Assert.Equal("training-plot", demos[23].Illustration);
        Assert.Equal("training-strategy", demos[27].Illustration);
    }

    [Fact]
    public void DecisionSlotsBindToTheirDomainMeaning()
    {
        var people = new ushort[] { 671, 670, 666, 667 }.Select(biography => new San9ScenarioPersonRecord(
            0, 6000, 0, 0, 0, 0, 0, biography, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            [], 0, 0, [], 0)).ToArray();
        var decisions = DecisionPresentationCompiler.Compile(people);
        TrainingMessages.Validate(decisions);
        DecisionMessageDefinition Line(TrainingLine line) => decisions.Shared[TrainingMessages.Key(line)];
        Assert.Equal("student", Line(TrainingLine.Gratitude).Speaker);
        Assert.Equal("mentor", Line(TrainingLine.Gratitude).Bindings["person.1"]);
        Assert.Equal("ruler", Line(TrainingLine.Request).Bindings["person.1"]);
        Assert.Equal("ruler", Line(TrainingLine.Appoint).Speaker);
        Assert.Equal("discoverer", Line(TrainingLine.BiographyDiscovery).Bindings["person.0"]);
        Assert.Equal("mentor", Line(TrainingLine.BiographyStudy).Bindings["person.0"]);
        Assert.Equal("focus", Line(TrainingLine.BiographyStudy).Bindings["string.0"]);
        Assert.Equal("messages.12830", Line(TrainingLine.BiographyTravel).Key);
        Assert.Equal("year", Line(TrainingLine.BiographyService).Bindings["number.0"]);
        Assert.Equal("army", Line(TrainingLine.BiographyService).Bindings["string.0"]);
        Assert.Equal("discoverer", Line(TrainingLine.Audience).Speaker);
        Assert.Equal("messages.12898", Line(TrainingLine.Promote).Key);
        Assert.Equal("messages.7998", decisions.Shared["merchant-investment-amount"].Key);
        Assert.Equal("actor", decisions.Shared["merchant-investment-amount"].Bindings["person.0"]);
        foreach (string branch in new[] { "success", "failure" })
            Assert.Equal("messages.6261", decisions.Events["search-recruitment"].Results[branch][0].Key);
        Assert.Empty(decisions.Events["alliance"].Introduction);
        foreach (var (role, accepted, refused) in new[] { ("gift", 6594, 6595), ("surrender", 6640, 6641) })
            foreach (var (choice, key) in new[] { ("accept", accepted), ("decline", refused) })
            {
                var summary = Assert.Single(decisions.Events[role].Results[choice], m => m.Speaker is null);
                Assert.Equal($"messages.{key}", summary.Key);
                Assert.Equal("requester-force", summary.Bindings["force.0"]);
                Assert.Equal("target-force", summary.Bindings["force.1"]);
                Assert.Equal(choice == "accept" ? "decision-success" : "decision-failure", summary.Sound);
            }
        Assert.Equal("盗贼", decisions.Subjects["bandits.14"]);
        Assert.Equal("海贼", decisions.Subjects["bandits.13"]);
        var succession = decisions.Shared["ending-succession-year"];
        Assert.Equal("messages.7628", succession.Key);
        Assert.Equal("ruler", succession.Bindings["person.0"]);
        Assert.Equal("succession-year", succession.Bindings["number.0"]);
        Assert.Equal("messages.6122", decisions.Shared["gift-return-confirmation"].Key);
        Assert.Equal("conflict-force", decisions.Shared["gift-return-confirmation"].Bindings["force.0"]);
        Assert.Equal("messages.6123", decisions.Shared["gift-corps-confirmation"].Key);
        Assert.Equal("conflict-corps-leader", decisions.Shared["gift-corps-confirmation"].Bindings["person.0"]);
        var progress = ExecutionPresentationCompiler.Compile();
        foreach (var (role, record, prompt) in new[] { ("improved",10037,7440), ("worsened",10038,7441),
            ("improved-band",10044,7237), ("worsened-band",9928,7238) })
        {
            Assert.Equal($"messages.{record}", progress.Records["relation-" + role].Key);
            Assert.Equal($"messages.{prompt}", progress.Feedback["relation-" + role].Key);
            if (role.EndsWith("-band", StringComparison.Ordinal))
                Assert.Equal("relation", progress.Records["relation-" + role].Bindings["string.0"]);
        }
        foreach (string role in new[] { "enemy-city", "enemy-place", "reinforce-from", "reinforce-to" })
            Assert.Equal("enemy-force", progress.Context[role].Bindings["force.0"]);
        foreach (var (role, key) in new[] { ("diplomacy-units-returned", "messages.7447"), ("diplomacy-corps-cleared", "messages.7448") })
        {
            Assert.Equal(key, progress.Records[role].Key); Assert.Equal(key, progress.Feedback[role].Key);
            Assert.Equal("force", progress.Records[role].Bindings["force.0"]);
            Assert.Equal("second-force", progress.Records[role].Bindings["force.1"]);
        }
        var volunteers = decisions.Events["volunteers"];

        Assert.Equal("messages.8013", volunteers.Prompt.Key);
        Assert.Equal("soldiers", volunteers.Prompt.Bindings["number.0"]);
        var offer = volunteers.Introduction.Single(m => m.Key == "messages.7925");
        Assert.Equal("soldiers", offer.Bindings["number.0"]);
        var result = volunteers.Results["Accept"].Single(m => m.Key == "messages.7926");
        Assert.Equal("soldiers", result.Bindings["number.0"]);
        Assert.Equal("soldiers", decisions.Events["bandit-mediation"].Results["success"]
            .Single(m => m.Key == "messages.7855").Bindings["number.0"]);
        Assert.Equal("dynasty-years", decisions.Events["emperor-transfer"].Results["decline"][0].Bindings["number.0"]);
        Assert.Equal("amount", decisions.Events["bribe"].Prompt.Bindings["number.0"]);
        var alliance = decisions.Events["alliance"];
        Assert.Equal("force", alliance.Prompt.Bindings["force.0"]);
        Assert.Equal("target-force", alliance.Prompt.Bindings["force.1"]);
        Assert.Equal("target-force", Assert.Single(alliance.Results["decline"]).Bindings["force.0"]);
        var declaration = decisions.Shared["alliance-leader-declaration"];
        Assert.Equal("messages.9392", declaration.Key);
        Assert.Equal("other", declaration.Speaker);
        Assert.Equal("target-force", declaration.Bindings["force.0"]);
    }
}
