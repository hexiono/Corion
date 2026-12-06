using System.Text.Json;
using Corion.Shell;

var checks=0;
void Valid(ChromeCustomizationOptions chrome) { ModsCustomizationOptions.Validate(new() { Chrome=chrome }); checks++; }
void Invalid(ChromeCustomizationOptions chrome)
{
    try { ModsCustomizationOptions.Validate(new() { Chrome=chrome }); }
    catch(ArgumentException) { checks++; return; }
    throw new Exception("Invalid shell customization was accepted.");
}
Valid(new());
foreach(var font in new[] { "modern","mono","serif" }) Valid(new() { Font=font });
Valid(new() { Background="#123abc",Input="#091122",Text="#FFFFFF",ButtonRadius=0,AddressRadius=0 });
Valid(new() { ButtonRadius=12,AddressRadius=16 });
Invalid(new() { Font="script" }); Invalid(new() { Font=null! });
foreach(var color in new[] { "red","#ABC","#12345678","url(x)","",null })
{
    if(color=="") continue;
    Invalid(new() { Background=color! }); Invalid(new() { Input=color! }); Invalid(new() { Text=color! });
}
foreach(var radius in new[] { -.01,12.01,double.NaN,double.PositiveInfinity }) Invalid(new() { ButtonRadius=radius });
foreach(var radius in new[] { -.01,16.01,double.NaN,double.NegativeInfinity }) Invalid(new() { AddressRadius=radius });
var legacy=JsonSerializer.Deserialize<ModsCustomizationOptions>("{}")!;
if(legacy.Chrome!=new ChromeCustomizationOptions()) throw new Exception("Legacy designs must retain default shell styling."); checks++;
var original=new ModsCustomizationOptions { Chrome=new() { Font="serif",Background="#102030",Input="#001122",Text="#F1F2F3",ButtonRadius=11,AddressRadius=14 } };
var roundTrip=JsonSerializer.Deserialize<ModsCustomizationOptions>(JsonSerializer.Serialize(original))!;
if(roundTrip.Chrome!=original.Chrome) throw new Exception("Shell style did not round trip."); checks++;
Console.WriteLine($"{checks} shell customization model checks passed.");
