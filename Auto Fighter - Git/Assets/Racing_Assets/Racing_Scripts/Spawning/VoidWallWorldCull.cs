using UnityEngine;

/// <summary>
/// Shared despawn threshold for world objects once the backward void wall is armed.
/// Anything with along-track distance behind the wall's swallow plane can never be reached again.
/// Nearby coins/traffic are never culled — closest-point projection on a winding track can
/// map a roadside object onto an older spline segment and look like it already passed the wall.
/// </summary>
public static class VoidWallWorldCull
{
    /// <summary>Planar radius around the player that is never void-culled.</summary>
    public const float KeepAlivePlanarMeters = 32f;
    /// <summary>Do not void-cull objects still this close behind the live player along the road.</summary>
    public const float KeepAliveAlongMeters = 8f;

    public static bool TryGetDeathAlong(out float deathAlong)
    {
        return RacingVoidWall.TryGetDeathAlong(out deathAlong);
    }

    public static bool HasPassedDeathPoint(float distAlongTrack)
    {
        if (!TryGetDeathAlong(out float deathAlong))
            return false;
        if (distAlongTrack >= deathAlong)
            return false;
        if (TryGetPlayerAlong(out float playerAlong)
            && distAlongTrack >= playerAlong - KeepAliveAlongMeters)
            return false;
        return true;
    }

    /// <summary>
    /// True when this world position's closest point on the road is behind the void-wall death plane.
    /// Skips objects still next to the player so a bad spline snap cannot delete them.
    /// </summary>
    public static bool HasWorldPassedDeathPoint(Vector3 worldPos)
    {
        if (IsNearPlayer(worldPos))
            return false;

        var wall = RacingVoidWall.Instance;
        if (wall == null || !wall.TryProjectAlongTrack(worldPos, out float along))
            return false;
        return HasPassedDeathPoint(along);
    }

    /// <summary>
    /// Prefer this when both a spline distance and a world position are known (NPC cars, movers).
    /// </summary>
    public static bool ShouldCull(float distAlongTrack, Vector3 worldPos)
    {
        if (IsNearPlayer(worldPos))
            return false;
        if (HasPassedDeathPoint(distAlongTrack))
            return true;
        return HasWorldPassedDeathPoint(worldPos);
    }

    /// <summary>
    /// Player-relative despawn line, advanced to the void-wall death plane when that is further forward.
    /// Never pushes the line past just-behind-the-player, so a mismatched wall meter cannot eat
    /// pickups/traffic sitting next to the car.
    /// </summary>
    public static float DespawnBeforeAlong(float playerDistAlongTrack, float despawnBehindDistance)
    {
        float threshold = playerDistAlongTrack - Mathf.Max(0f, despawnBehindDistance);
        if (TryGetDeathAlong(out float deathAlong))
        {
            float wallLine = Mathf.Min(deathAlong, playerDistAlongTrack - KeepAliveAlongMeters);
            threshold = Mathf.Max(threshold, wallLine);
        }
        return threshold;
    }

    public static bool ShouldDespawnAlong(float distAlongTrack, float playerDistAlongTrack, float despawnBehindDistance)
    {
        if (HasPassedDeathPoint(distAlongTrack))
            return true;
        return distAlongTrack < playerDistAlongTrack - Mathf.Max(0f, despawnBehindDistance);
    }

    public static bool IsNearPlayer(Vector3 worldPos)
    {
        if (!TryGetPlayerTransform(out Transform player) || player == null)
            return false;

        Vector3 delta = worldPos - player.position;
        delta.y = 0f;
        return delta.sqrMagnitude <= KeepAlivePlanarMeters * KeepAlivePlanarMeters;
    }

    private static bool TryGetPlayerAlong(out float along)
    {
        along = 0f;
        var wall = RacingVoidWall.Instance;
        if (wall != null && wall.TryGetPlayerAlong(out along))
            return true;
        return false;
    }

    private static bool TryGetPlayerTransform(out Transform player)
    {
        player = null;
        var wall = RacingVoidWall.Instance;
        if (wall != null && wall.PlayerTransform != null)
        {
            player = wall.PlayerTransform;
            return true;
        }

        var car = CarController.Instance;
        if (car != null)
        {
            player = car.transform;
            return true;
        }

        return false;
    }
}
