namespace DarkwoodMultiplayerFramework.Protocol;

public static class OptionalScenery
{
    // These trailer props may be absent after the game reloads a chapter-one save.
    public static bool CanOmit(EntityBindingEntryWire entry, EntityStateWire state)
    {
        if (!state.Persistent || entry.EntityValue != state.Value || entry.Kind != state.Kind ||
            entry.SaveableUid <= 0 || (entry.Kind != EntityKindWire.Item && entry.Kind != EntityKindWire.Inventory))
            return false;
        if (entry.ObjectName != "deadbody_animal_border_main_cottageTrailer_01" &&
            entry.ObjectName != "ravens_border_main_cottageTrailer_01") return false;
        if (state.Payloads.Length != 1 || state.Payloads[0].Schema != TypedWorldState.Item) return false;
        TypedWorldState.Validate(TypedWorldState.Item, state.Payloads[0].Data);
        return true;
    }
}
