using System.Text;
using VersoPdf.Documents;
using VersoPdf.Flatten;
using Xunit;

namespace VersoPdf.Tests;

// U-F21-08, U-FV-06: an annotation's /Subtype may be an indirect object; qpdf --json=2 then prints it as a reference
// ("/Subtype": "11 0 R", with "obj:11 0 R": {"value": "/FreeText"}). It is the same annotation as with a direct name.
public class IndirectSubtypeTests
{
    // qpdf --json=2 shape: pages[].object, then every object under qpdf[1]["obj:N 0 R"].value
    static string Doc(params (int Obj, string Value)[] objects)
    {
        var pages = objects.Where(o => o.Value.Contains("\"/Type\":\"/Page\"", StringComparison.Ordinal))
            .Select((o, i) => $"{{\"object\":\"{o.Obj} 0 R\",\"pageposfrom1\":{i + 1}}}");
        var body = string.Join(",", objects.Select(o => $"\"obj:{o.Obj} 0 R\":{{\"value\":{o.Value}}}"));
        return $"{{\"version\":2,\"pages\":[{string.Join(",", pages)}],\"qpdf\":[{{\"jsonversion\":2}},{{{body}}}]}}";
    }

    // Page 3 with annotation 10, whose /Subtype is object 11 holding the name.
    static string IndirectSubtypeDoc(string subtype) => Doc(
        (3, "{\"/Type\":\"/Page\",\"/Annots\":[\"10 0 R\"]}"),
        (10, "{\"/Type\":\"/Annot\",\"/Subtype\":\"11 0 R\",\"/Contents\":\"u:indirect note\"}"),
        (11, $"\"/{subtype}\""));

    static MemoryStream Json(string json) => new(Encoding.UTF8.GetBytes(json));

    [Trait("Req", "F21")]
    [Theory] // U-F21-08: a PDF with markup annotations is never inserted, whatever the form of its /Subtype
    [InlineData("FreeText", 1)]
    [InlineData("Square", 1)]
    [InlineData("Link", 0)]
    public void U_F21_08_an_indirect_subtype_is_resolved_before_counting_markup_annotations(string subtype, int expected)
    {
        var r = MarkupScan.Analyze(Json(IndirectSubtypeDoc(subtype)));
        Assert.False(r.CheckFailed);
        Assert.Equal(expected, r.Count);
        string[] subtypes = expected == 1 ? [subtype] : [];
        Assert.Equal(subtypes, r.Subtypes);
    }

    [Trait("Req", "F6")]
    [Fact] // U-FV-06: a free text without appearance is listed as free text, with its text, even when its /Subtype is indirect
    public void U_FV_06_an_indirect_FreeText_subtype_is_listed_as_FreeText_with_its_text()
    {
        var r = FlattenVerifier.Analyze(Json(IndirectSubtypeDoc("FreeText")));
        Assert.True(r.Possible);
        var item = Assert.Single(r.Items);
        Assert.Equal(1, item.Page);
        Assert.Equal("FreeText", item.Subtype);
        Assert.Equal("indirect note", item.Excerpt);
    }
}
