using System;

namespace TheLastSignal.Core
{
    public static class RoleAssignmentUtility
    {
        private static readonly SurvivorRole[] AllRoles =
        {
            SurvivorRole.Engineer,
            SurvivorRole.DroneOperator,
            SurvivorRole.Logistics
        };

        public static SurvivorRole[] AssignRandomRoles(int survivorCount, Random rng)
        {
            int count = Math.Clamp(survivorCount, 0, AllRoles.Length);
            SurvivorRole[] shuffled = (SurvivorRole[])AllRoles.Clone();

            for (int i = shuffled.Length - 1; i > 0; i--)
            {
                int j = rng.Next(i + 1);
                (shuffled[i], shuffled[j]) = (shuffled[j], shuffled[i]);
            }

            SurvivorRole[] result = new SurvivorRole[count];
            Array.Copy(shuffled, result, count);
            return result;
        }
    }
}
