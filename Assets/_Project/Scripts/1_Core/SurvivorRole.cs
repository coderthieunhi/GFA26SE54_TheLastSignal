namespace TheLastSignal.Core
{
    /// <summary>
    /// Canonical Survivor role kits (slots 0-2), synchronized across PostgreSQL character_roles,
    /// Backend GameCharacterRole, Admin Web Portal, and Unity. Slot 3 is always Shade.
    /// </summary>
    public enum SurvivorRole
    {
        Engineer = 0,
        DroneOperator = 1,
        Logistics = 2
    }

    public enum SoloDifficulty
    {
        Easy = 0,
        Normal = 1,
        Hard = 2
    }
}
