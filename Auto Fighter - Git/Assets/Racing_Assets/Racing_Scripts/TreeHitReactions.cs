using UnityEngine;

/// <summary>
/// When a tree is struck, the tree does a slow planted fall.
/// Explosion hits (thrown props, a charging beast, an NPC blast) pass fastFall and slam it down.
/// Scripted movers lose their path and get a small knock-away.
/// Thrown obstacles explode as usual; gorilla props take a light physics pop.
/// </summary>
public static class TreeHitReactions
{
    public static bool IsTree(Collider other)
    {
        return GetTree(other) != null;
    }

    public static RacingObstacle GetTree(Collider other)
    {
        if (other == null)
            return null;
        var ro = other.GetComponentInParent<RacingObstacle>();
        if (ro == null || ro.Type != ObstacleTyping.Tree)
            return null;
        return ro;
    }

    public static bool TryBeginTreeFallFromHit(
        Collider treeCollider,
        Collider hitter,
        Vector3 hitterWorldPos,
        Vector3 hitterVelocity,
        float impactSpeed,
        bool fastFall = false)
    {
        var tree = GetTree(treeCollider);
        if (tree == null)
            return false;

        Vector3 fallDir = hitterVelocity;
        fallDir.y = 0f;
        Vector3 away = tree.transform.position - hitterWorldPos;
        away.y = 0f;
        if (fallDir.sqrMagnitude > 0.25f && away.sqrMagnitude > 0.0001f)
        {
            if (Vector3.Dot(fallDir.normalized, away.normalized) < 0.2f)
                fallDir = away;
        }
        else if (fallDir.sqrMagnitude < 0.25f)
            fallDir = away;
        fallDir.y = 0f;
        if (fallDir.sqrMagnitude < 0.01f)
            fallDir = tree.transform.forward;

        tree.TryBeginTreeFall(fallDir, impactSpeed, hitter, fastFall);
        ApplyHitterReaction(hitter, tree, fallDir, tree.transform.position, impactSpeed);
        return true;
    }

    public static void ApplyHitterReaction(
        Collider hitter,
        RacingObstacle tree,
        Vector3 treeFallDir,
        Vector3 contact,
        float relSpeed)
    {
        if (hitter == null || tree == null)
            return;
        if (hitter.GetComponentInParent<CarController>() != null)
            return;
        if (hitter.GetComponentInParent<SoftCrashHop>() != null)
            return;
        if (hitter.transform.root == tree.transform.root)
            return;

        Vector3 away = hitter.transform.position - tree.transform.position;
        away.y = 0f;
        if (away.sqrMagnitude < 0.0001f)
            away = -treeFallDir;
        away.y = 0f;
        if (away.sqrMagnitude < 0.0001f)
            away = hitter.transform.forward;
        away.Normalize();

        float speed = Mathf.Max(relSpeed, 3f);

        var thrown = hitter.GetComponentInParent<ThrownObstacle>();
        if (thrown != null)
            return;

        var gorilla = hitter.GetComponentInParent<GorillaThrownProp>();
        if (gorilla != null)
        {
            gorilla.ApplyTreeBounce(away, contact);
            return;
        }

        var cross = hitter.GetComponentInParent<CrossTrackObstacle>();
        if (cross != null)
        {
            cross.ApplyTreeHit(away, speed);
            return;
        }

        var shuttle = hitter.GetComponentInParent<ShuttleTrackObstacle>();
        if (shuttle != null)
        {
            shuttle.ApplyTreeHit(away, speed);
            return;
        }

        var npc = hitter.GetComponentInParent<NPCTrafficCar>();
        if (npc != null)
        {
            npc.ApplyTreeImpactCrash(away, speed, hitter);
            return;
        }

        var bounce = hitter.GetComponentInParent<TrackObstacleBounceBack>();
        if (bounce != null)
        {
            bounce.ApplyTreeHit(away, contact, speed);
            return;
        }

        var beast = hitter.GetComponentInParent<TrackCreature>();
        if (beast != null && beast.IsLargeCreature)
        {
            beast.ApplyTreeHit(tree.GetComponentInChildren<Collider>() ?? hitter, speed);
            return;
        }

        var log = hitter.GetComponentInParent<RollingLogAlongTrack>();
        if (log != null)
            log.ApplyTreeHit(away, speed);
    }
}
