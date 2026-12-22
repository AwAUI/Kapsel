using System.Text.Json;
using System.Text.Json.Serialization;

namespace Kapsel.Desktop;

[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(UserSettings))]
[JsonSerializable(typeof(List<Batch>))]
internal partial class DesktopJson : JsonSerializerContext
{
    // Preferences use the original PascalCase format; history follows the recipe.
    internal static readonly DesktopJson History = new(new JsonSerializerOptions(Recipe.Json));
}
