using System.Text.Json;
using System.Text.Json.Serialization;

namespace San9.Core.Domain;

internal sealed class TacticEffectAreaJsonConverter : JsonConverter<TacticEffectArea>
{
    public override TacticEffectArea Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.Number
            ? new(TacticAreaMode.FootprintDistance, reader.GetInt32())
            : JsonSerializer.Deserialize<TacticEffectArea>(ref reader, options);

    public override void Write(Utf8JsonWriter writer, TacticEffectArea value, JsonSerializerOptions options)
    {
        if (value.Mode == TacticAreaMode.FootprintDistance && value.FacilityOpportunityBonus == 0)
            writer.WriteNumberValue(value.Radius);
        else
            JsonSerializer.Serialize(writer, value, options);
    }
}
