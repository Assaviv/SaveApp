using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using SaveApp.Contracts;

namespace CollectionsDB.Services.Events;

/// <summary>How CAP writes a <see cref="CollectionsEvent"/>, as contracts/schemas/events.yaml declares it.</summary>
public static class EventJson
{
    public static void Configure(JsonSerializerOptions options)
    {
        // The default encoder writes ' < and every non-ASCII letter as 6 bytes, tripling Hebrew text. Its escaping is
        // for JSON inside HTML; this JSON only goes to Postgres and Kafka.
        options.Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
        options.Converters.Add(new JsonStringEnumConverter()); // enums travel by name, like the API
        options.TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { OmitUnsetFields } };
    }

    // The event's optional fields (collection, card, deleted, valueOmitted) are absent when unset: the contract doesn't
    // allow null there. Only the event itself: inside a card, "value": null is valid and required.
    private static void OmitUnsetFields(JsonTypeInfo type)
    {
        if (type.Type != typeof(CollectionsEvent)) return;
        foreach (var property in type.Properties.Where(p => !p.IsExtensionData))
        {
            property.ShouldSerialize = (_, value) => value is not null;
        }
    }
}
