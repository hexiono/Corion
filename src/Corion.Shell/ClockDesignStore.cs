using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Corion.Shell;

internal static class ClockDesignStore
{
    private sealed record Design(int SchemaVersion, ClockCustomizationOptions Clock);
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy=JsonNamingPolicy.CamelCase, WriteIndented=true,
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow, MaxDepth=8 };
    internal static ClockCustomizationOptions Read(string path)
    {
        using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(file.Length is <2 or >16384) throw new ArgumentException("Clock designs must be JSON files smaller than 16 KB.");
        using var reader=new StreamReader(file,new UTF8Encoding(false,true));return Parse(reader.ReadToEnd());
    }
    internal static ClockCustomizationOptions Parse(string text)
    {
        if(Encoding.UTF8.GetByteCount(text)>16384) throw new ArgumentException("The clock design is too large.");
        Design design;
        try { design=JsonSerializer.Deserialize<Design>(text,Json) ?? throw new ArgumentException("The clock design is empty."); }
        catch(JsonException error){throw new ArgumentException("Choose a valid declarative Corion clock design.",error);}
        if(design.SchemaVersion!=1)throw new ArgumentException("This clock design version is not supported.");
        ClockCustomizationOptions.Validate(design.Clock);
        if(design.Clock.FaceAsset.Length!=0)throw new ArgumentException("Choose clock pictures or GIFs separately after importing a design.");
        return design.Clock;
    }
    internal static string Export(ClockCustomizationOptions clock)
    {
        ClockCustomizationOptions.Validate(clock);return JsonSerializer.Serialize(new Design(1,clock with {FaceAsset=""}),Json);
    }
}
