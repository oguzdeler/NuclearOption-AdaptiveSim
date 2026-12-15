namespace NuclearOption.AdaptiveSim.Simulation
{
    public enum SimLevel : byte
    {
        Full = 0,     // L0: Player, combat, incoming missiles, nearby interactions
        Reduced = 1,  // L1: Distant non-combat aircraft, vehicles, mid-course missiles
        Minimal = 2,  // L2: Very distant inactive units, distant debris
        Sleeping = 3  // L3: Stationary wreckage, settled debris, idle distant objects
    }
}
