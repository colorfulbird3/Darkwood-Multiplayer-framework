using Xunit;
using DarkwoodMultiplayerFramework.Protocol;

public class OptionalSceneryTests
{
    const string Raven = "ravens_border_main_cottageTrailer_01";
    static bool Check(string name = Raven, byte kind = 4, ushort schema = 4, int size = 13, ulong id = 1, bool persistent = true)
    {
        var entry = new EntityBindingEntryWire(1, kind, "Item", 3214, "", name, 0, 0, 0);
        var state = new EntityStateWire(id, persistent, kind, 0,0,0,0,0,0,1,0,0,0,0,"",0,1,
            new[] { new EntityStatePayload(schema, new byte[size]) });
        return OptionalScenery.CanOmit(entry, state);
    }
    [Fact] public void OnlyKnownProps()
    {
        Assert.True(Check());
        Assert.True(Check("deadbody_animal_border_main_cottageTrailer_01", 5));
        Assert.False(Check("unknown"));
        Assert.False(Check(id: 2));
        Assert.False(Check(persistent: false));
    }
    [Fact] public void RejectCriticalOrCorrupt()
    {
        Assert.False(Check(kind: 1));
        Assert.False(Check(schema: 7));
        Assert.Throws<InvalidDataException>(() => Check(size: 12));
    }
    [Fact] public void ChapterOneTrailerJoinRegression()
    {
        const ulong id = 18387863755218448262UL;
        const string name = "deadbody_animal_border_main_cottageTrailer_01";
        var entry = new EntityBindingEntryWire(id, EntityKindWire.Item, "Item", 2928,
            "TRAILER!#0/" + name + "#0", name, 10304, 0, -3100);
        var item = new EntityStatePayload(TypedWorldState.Item, new byte[13]);
        EntityStateWire State(params EntityStatePayload[] payloads) =>
            new EntityStateWire(id, true, EntityKindWire.Item, 10304,0,-3100,0,0,0,1,0,0,0,0,"",0,1,payloads);
        Assert.True(OptionalScenery.CanOmit(entry, State(item)));
        Assert.False(OptionalScenery.CanOmit(entry, State(item, new EntityStatePayload(TypedWorldState.Light, new byte[7]))));
    }
}
