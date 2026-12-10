// W10.1: the other player's minimap arrow (PlayerLabels). Seated in a vehicle (driver or passenger) the car's own original
// minimap icon shows them, so the arrow is hidden (no overlapping / double icons); on foot it is shown.
namespace TS2MP.Shared
{
    public static class BlipRules
    {
        public static bool ShowArrow(bool freshPose, bool inVehicle) { return freshPose && !inVehicle; }
    }
}
