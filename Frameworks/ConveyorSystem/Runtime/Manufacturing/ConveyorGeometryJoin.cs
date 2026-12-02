using System;
using UnityEngine;

namespace Com.Scheherazade.Common.Frameworks.ConveyorSystem
{
    /// <summary>Shared lateral offset intersection for generated deck and rim cross-sections.</summary>
    internal static class ConveyorGeometryJoin
    {
        // Retain the generated geometry's near-reversal tolerance. This bounds the
        // unit-width miter length to 200 without silently narrowing a sharp join.
        private const float MinimumDirectionSquared = 0.0001f;

        internal static Vector3 GetLateralMiter(ConveyorPath path, int index)
        {
            Vector3 point = path.GetPoint(index);
            Vector3 incoming = (point - path.GetPoint((index + path.PointCount - 1) % path.PointCount)).normalized;
            Vector3 outgoing = (path.GetPoint((index + 1) % path.PointCount) - point).normalized;
            Vector3 incomingRight = Vector3.Cross(path.Up, incoming).normalized;
            Vector3 outgoingRight = Vector3.Cross(path.Up, outgoing).normalized;
            Vector3 direction = incomingRight + outgoingRight;
            float squared = direction.sqrMagnitude;
            if (squared < MinimumDirectionSquared)
            {
                throw new ArgumentException(
                    $"Generated conveyor geometry cannot make a reversing lateral cusp at path point {index}. Round the authored corner."
                );
            }

            // Dot(miter, incomingRight) == Dot(miter, outgoingRight) == 1:
            // multiplying by any signed lateral distance preserves that distance
            // from both adjoining segments, including a rim's radial offsets.
            return direction * (2f / squared);
        }
    }
}
