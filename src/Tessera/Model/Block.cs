using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tessera.Model;

public enum BlockType
{
    Text, Heading1, Heading2, Heading3, Bullet, Number, Todo, Toggle, Quote, Callout, Code, Divider,
    Image, File, Bookmark, Contents, Page, Database, Table, Columns, Column,
}

public sealed class Block
{
    public string Id { get; set; } = Ids.New();
    public BlockType Type { get; set; }
    public RichText Text { get; set; } = new();
    public List<Block> Children { get; set; } = [];
    public bool Checked { get; set; }
    public bool Collapsed { get; set; }
    /// <summary>Background colour name from the palette.</summary>
    public string? Color { get; set; }
    /// <summary>Callout emoji, or code language.</summary>
    public string? Extra { get; set; }
    /// <summary>Attachment file name, bookmark address, or id of the linked page/database.</summary>
    public string? Ref { get; set; }
    /// <summary>Image width, or the relative width of a column. 0 means automatic.</summary>
    public double Width { get; set; }
    public List<List<RichText>>? Cells { get; set; }

    public Block() { }
    public Block(BlockType type, string text = "") { Type = type; Text = new RichText(text); }

    [JsonIgnore]
    public bool HasText => Type is not (BlockType.Divider or BlockType.Contents or BlockType.Page or BlockType.Database
        or BlockType.Table or BlockType.Columns or BlockType.Column or BlockType.Image or BlockType.File or BlockType.Bookmark);
    [JsonIgnore]
    public bool IsHeading => Type is BlockType.Heading1 or BlockType.Heading2 or BlockType.Heading3;
    [JsonIgnore]
    public bool IsList => Type is BlockType.Bullet or BlockType.Number or BlockType.Todo or BlockType.Toggle;
    [JsonIgnore]
    public bool CanNest => HasText && Type != BlockType.Code;

    public Block Copy(bool newIds = true)
    {
        var b = Json.Read<Block>(Json.Write(this));
        if (newIds) foreach (var x in Walk([b])) x.Id = Ids.New();
        return b;
    }

    public static IEnumerable<Block> Walk(IEnumerable<Block> blocks)
    {
        foreach (var b in blocks)
        {
            yield return b;
            foreach (var c in Walk(b.Children)) yield return c;
        }
    }

    public IEnumerable<RichText> Texts() => Cells is null ? [Text] : Cells.SelectMany(r => r).Prepend(Text);
}

public static class Ids
{
    public static string New() => Guid.NewGuid().ToString("N");
}

public static class Json
{
    static readonly JsonSerializerOptions Options = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
        Converters = { new JsonStringEnumConverter() },
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Options);
    public static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json, Options)
        ?? throw new InvalidDataException("Unexpected empty JSON value.");
}
