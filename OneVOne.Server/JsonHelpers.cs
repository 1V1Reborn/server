using System.Text.Json.Nodes;

namespace OneVOne;

static class JsonHelpers
{
    extension(JsonNode node)
    {
        /// <summary>The object at <paramref name="key"/>, created when it's missing.</summary>
        public JsonObject Obj(string key)
        {
            if (node[key] is JsonObject found) return found;
            var made = new JsonObject();
            node[key] = made;
            return made;
        }

        /// <summary>The list at <paramref name="key"/>, created when it's missing.</summary>
        public JsonArray List(string key)
        {
            if (node[key] is JsonArray found) return found;
            var made = new JsonArray();
            node[key] = made;
            return made;
        }

        public double Number(string key, double missing = 0) =>
            node[key] is not JsonValue value ? missing
            : value.TryGetValue<int>(out var whole) ? whole
            : value.TryGetValue<long>(out var big) ? big
            : value.TryGetValue<double>(out var number) ? number
            : missing;

        public int Int(string key, int missing = 0) => (int)Math.Clamp(node.Number(key, missing), int.MinValue, int.MaxValue);
        public string? Str(string key) => node[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
        public bool Flag(string key) => node[key] is JsonValue value && value.TryGetValue<bool>(out var flag) && flag;
        /// <summary>Adds to a number, which never drops below zero.</summary>
        public void Change(string key, int amount) => node[key] = (int)Math.Clamp((long)node.Int(key) + amount, 0, int.MaxValue);
    }

    extension(JsonArray list)
    {
        public IEnumerable<JsonNode> Nodes => list.OfType<JsonNode>();
        public bool Has(string id) => list.Any(item => item is JsonValue value && value.TryGetValue<string>(out var text) && text == id);
        public void AddOnce(string id) { if (!list.Has(id)) list.Add(id); }
    }
}
