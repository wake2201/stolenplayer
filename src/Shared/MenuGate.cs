// 0.1.8: a personal menu (inventory, storage, shop, workbenches, tutorial page, travel menu, associate menu) no longer stops the world
// in a multiplayer session. The original pauses with ONE Time.timeScale = 0 store per menu method; that store ends here instead.
//   session: the store opens the gate, nothing is written, the world keeps running; the local player's inputs read "paused".
//   no session: the original value is written (single player unchanged).
// Loading, the caught screen and the Jail hold write timeScale elsewhere and never pass through this gate.
namespace TS2MP.Shared
{
    public sealed class MenuGate
    {
        public static readonly string[] Writers =
        {
            "PlayerScript.EnableInventory", "PlayerScript.DisableInventory", "PlayerScript.OpenStorage", "PlayerScript.Pawn_Shop_Activate", "PlayerScript.Junkyard_Shop_Activate",
            "PlayerScript.Pick_Jewelery_Activate", "PlayerScript.Hack_Electronics_Activate", "PlayerScript.EnableTutorial", "PlayerScript.DisableTutorial",
            "PlayerScript.ShowTownSelection", "PlayerScript.DisableTownSelection", "CodenameAI.EnableUI", "CodenameAI.DisableUI", "HeistManager.EnableHeistUI"
        };
        public static readonly string[] Readers =
        {
            "PlayerScript.Update", "PlayerScript.OpenStorage", "PlayerCameraBehavior.Update", "CarController.Update", "GameManager.Update", "PhoneControls.Update", "DroneManager.Update",
            "Keyfob.Update", "HackingLaptop.Update", "Night_Vision_Script.Update", "Radio.Update", "RadioManager.Update", "SaveGame.Update", "Parking.Update", "Inventory.Update",
            "StorySequence.Update", "StoryManager.Update", "UI_Tip_Manager.Update", "WarningHide.Update", "GetSavedKey.Update", "CheckItemEnable.Update", "ActivateIfSkillNotLearned.Update"
        };

        public bool Live { get; private set; }
        public bool Open { get; private set; }
        public bool Travel { get; private set; }   // the travel menu: a car the local player drives is held with its handbrake
        public long Opened, Closed;

        public void Begin() { Live = true; Open = Travel = false; }

        // The value an original menu store may write now; false = the store is only remembered.
        public bool Store(float value, bool travel)
        {
            bool pause = value <= 0f;
            if (pause && Live) { if (!Open) Opened++; Open = true; Travel = travel; return false; }
            if (!pause) Close();
            return true;
        }

        public void Close() { if (Open) Closed++; Open = Travel = false; }

        // What the original input readers see as Time.timeScale.
        public float InputScale(float timeScale) { return Open ? 0f : timeScale; }

        // Session over: true = a menu is still open and has to pause again like the original.
        public bool End() { bool repause = Live && Open; Live = false; Open = Travel = false; return repause; }
    }
}
