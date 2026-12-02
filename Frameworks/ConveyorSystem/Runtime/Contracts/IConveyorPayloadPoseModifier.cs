using UnityEngine;

namespace Com.Scheherazade.Common.Frameworks.ConveyorSystem
{
    /// <summary>
    /// Caller-owned synchronous visual-only adjustment, after seeded jitter and before scale is applied.
    /// Modify only the copied pose; do not mutate/reenter the transport world during rendering.
    /// The view does not retain or dispose this modifier. Output position/rotation must be finite.
    /// </summary>
    public interface IConveyorPayloadPoseModifier
    {
        void Apply(in ConveyorFrameItem item, ref Pose visualPose);
    }
}
