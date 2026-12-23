using TheLastSignal.Core;

namespace TheLastSignal.Systems.Objectives
{
    /// <summary>
    /// Plain data for the current session objective. Intentionally small so Epic 8 can swap this
    /// for <see cref="TheLastSignal.Systems.Tasks.TaskData"/> without rewriting the session loop.
    /// </summary>
    [System.Serializable]
    public struct ObjectiveData
    {
        public const string EvacuateObjectiveId = "evacuate_airlock";

        public string Id;
        public string Description;
        public ObjectiveStatus Status;

        public static ObjectiveData ActivateReactor()
        {
            return new ObjectiveData
            {
                Id = "activate_reactor",
                Description = GameLocalization.Text(
                    "Xuống Lò Phản Ứng và kích hoạt quá trình hủy lõi",
                    "Reach Reactor Core & Activate Meltdown"),
                Status = ObjectiveStatus.NotStarted
            };
        }

        public static ObjectiveData EvacuateAirlock()
        {
            return new ObjectiveData
            {
                Id = EvacuateObjectiveId,
                Description = GameLocalization.Text(
                    "SƠ TÁN! Chạy về Phòng An Toàn (Cạnh Airlock) trước khi lò phát nổ!",
                    "EVACUATE! Return to Safe Room (West of Airlock) before Meltdown!"),
                Status = ObjectiveStatus.NotStarted
            };
        }

        public static ObjectiveData ReachTheExit()
        {
            return new ObjectiveData
            {
                Id = "reach_exit",
                Description = GameLocalization.Text(
                    "Rút về Phòng An Toàn (Cạnh Airlock)",
                    "Reach the Safe Room (West of Airlock)"),
                Status = ObjectiveStatus.NotStarted
            };
        }
    }
}
