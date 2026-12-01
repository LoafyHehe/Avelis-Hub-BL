using UnityEngine;

namespace AvelisHubBL.Features;

internal static class EspMath
{
    internal const int JointCount = 17;
    internal const int BoneSegmentCount = 16;
    private const int CachedMeterCap = 300;

    internal static readonly (int A, int B, int FallbackA)[] BoneConnections =
    {
        (4, 3, -1),  // Head -> Neck
        (3, 2, 4),   // Neck -> Chest (fallback Head -> Chest)
        (2, 1, -1),  // Chest -> Spine
        (1, 0, -1),  // Spine -> Hips
        (2, 5, -1),  // Chest -> LeftUpperArm
        (5, 6, -1),  // LeftUpperArm -> LeftLowerArm
        (6, 7, -1),  // LeftLowerArm -> LeftHand
        (2, 8, -1),  // Chest -> RightUpperArm
        (8, 9, -1),  // RightUpperArm -> RightLowerArm
        (9, 10, -1), // RightLowerArm -> RightHand
        (0, 11, -1), // Hips -> LeftUpperLeg
        (11, 12, -1),// LeftUpperLeg -> LeftLowerLeg
        (12, 13, -1),// LeftLowerLeg -> LeftFoot
        (0, 14, -1), // Hips -> RightUpperLeg
        (14, 15, -1),// RightUpperLeg -> RightLowerLeg
        (15, 16, -1),// RightLowerLeg -> RightFoot
    };

    private static readonly string[] CachedMeterStrings = BuildMeterCache();

    private static string[] BuildMeterCache()
    {
        var arr = new string[CachedMeterCap + 1];
        for (var i = 0; i <= CachedMeterCap; i++)
            arr[i] = $"{i}m";
        return arr;
    }

    internal static string FormatMeters(int meters)
    {
        var clamped = meters < 0 ? 0 : meters;
        return clamped <= CachedMeterCap ? CachedMeterStrings[clamped] : $"{clamped}m";
    }

    internal static bool IsFinite(Vector3 v) =>
        float.IsFinite(v.x) && float.IsFinite(v.y) && float.IsFinite(v.z);

    internal static Color32 ToColor32(Color c) => new(
        (byte)Math.Clamp(MathF.Round(c.r * 255f), 0f, 255f),
        (byte)Math.Clamp(MathF.Round(c.g * 255f), 0f, 255f),
        (byte)Math.Clamp(MathF.Round(c.b * 255f), 0f, 255f),
        (byte)Math.Clamp(MathF.Round(c.a * 255f), 0f, 255f));

    internal static Color32 WithAlpha(Color c, byte alpha) => new(
        (byte)Math.Clamp(MathF.Round(c.r * 255f), 0f, 255f),
        (byte)Math.Clamp(MathF.Round(c.g * 255f), 0f, 255f),
        (byte)Math.Clamp(MathF.Round(c.b * 255f), 0f, 255f),
        alpha);

    internal static Color32 HealthColor32(float ratio)
    {
        var t = Math.Clamp(ratio, 0f, 1f);
        float r, g, b;
        if (t < 0.5f)
        {
            var u = t * 2f;
            r = 0.96f;
            g = 0.24f + (0.78f - 0.24f) * u;
            b = 0.28f + (0.20f - 0.28f) * u;
        }
        else
        {
            var u = (t - 0.5f) * 2f;
            r = 0.96f + (0.18f - 0.96f) * u;
            g = 0.78f + (0.90f - 0.78f) * u;
            b = 0.20f + (0.44f - 0.20f) * u;
        }
        return new Color32(
            (byte)MathF.Round(r * 255f),
            (byte)MathF.Round(g * 255f),
            (byte)MathF.Round(b * 255f),
            245);
    }

    internal static void ComputeUprightBillboardBasis(
        Vector3 camPos,
        Vector3 camForward,
        Vector3 targetPos,
        out Vector3 right,
        out Vector3 up,
        out Vector3 towardCam)
    {
        var dx = targetPos.x - camPos.x;
        var dz = targetPos.z - camPos.z;
        var sq = dx * dx + dz * dz;
        Vector3 dirXZ;
        if (sq > 1e-5f)
        {
            var inv = 1f / MathF.Sqrt(sq);
            dirXZ = new Vector3(dx * inv, 0f, dz * inv);
        }
        else
        {
            var fx = camForward.x;
            var fz = camForward.z;
            var fsq = fx * fx + fz * fz;
            if (fsq > 1e-5f)
            {
                var inv = 1f / MathF.Sqrt(fsq);
                dirXZ = new Vector3(fx * inv, 0f, fz * inv);
            }
            else
            {
                dirXZ = Vector3.forward;
            }
        }

        up = Vector3.up;
        towardCam = -dirXZ;
        // Unity left-handed cross(up, dirXZ) gives camera-right vector
        right = new Vector3(dirXZ.z, 0f, -dirXZ.x);
    }

    internal static bool ResolveSkeletonJoints(
        Transform?[] rawBones,
        Transform headTr,
        float avatarHeight,
        Vector3?[] outJoints,
        out bool hasRealBodyBones)
    {
        Array.Clear(outJoints, 0, outJoints.Length);
        hasRealBodyBones = false;

        var headPos = headTr.position;
        if (!IsFinite(headPos))
            return false;

        var h = Math.Clamp(float.IsFinite(avatarHeight) ? avatarHeight : 1.68f, 0.45f, 4.0f);
        var maxSpan = MathF.Max(4.5f, h * 2.5f);
        var maxSpanSq = maxSpan * maxSpan;

        var count = Math.Min(rawBones.Length, JointCount);
        for (var i = 0; i < count; i++)
        {
            var bone = rawBones[i];
            if (!Core.GameApi.Alive(bone)) continue;
            var pos = bone!.position;
            if (!IsFinite(pos)) continue;
            var d = pos - headPos;
            if (d.sqrMagnitude > maxSpanSq) continue;
            outJoints[i] = pos;
            if (i != 4)
                hasRealBodyBones = true;
        }

        outJoints[4] ??= headPos;

        var up = Vector3.up;
        var fwdRaw = headTr.forward;
        var fwd = IsFinite(fwdRaw) ? new Vector3(fwdRaw.x, 0f, fwdRaw.z) : Vector3.forward;
        if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;
        fwd.Normalize();
        var right = new Vector3(fwd.z, 0f, -fwd.x);

        outJoints[3] ??= headPos - up * (h * 0.08f);
        var chestPos = outJoints[2] ?? (headPos - up * (h * 0.22f));
        outJoints[2] = chestPos;
        outJoints[1] ??= headPos - up * (h * 0.37f);
        var hipsPos = outJoints[0] ?? (headPos - up * (h * 0.52f));
        outJoints[0] = hipsPos;

        var leftUpperArm = outJoints[5] ?? (chestPos - right * (h * 0.13f));
        outJoints[5] = leftUpperArm;
        if (!outJoints[6].HasValue && outJoints[7] is { } leftHand)
            outJoints[6] = Vector3.Lerp(leftUpperArm, leftHand, 0.52f);

        var rightUpperArm = outJoints[8] ?? (chestPos + right * (h * 0.13f));
        outJoints[8] = rightUpperArm;
        if (!outJoints[9].HasValue && outJoints[10] is { } rightHand)
            outJoints[9] = Vector3.Lerp(rightUpperArm, rightHand, 0.52f);

        var hasAnyLeftLeg = outJoints[11].HasValue || outJoints[12].HasValue || outJoints[13].HasValue;
        if (!hasAnyLeftLeg)
        {
            var lHip = hipsPos - right * (h * 0.085f);
            var lKnee = lHip - up * (h * 0.23f);
            var lFoot = lKnee - up * (h * 0.22f);
            outJoints[11] = lHip;
            outJoints[12] = lKnee;
            outJoints[13] = lFoot;
        }

        var hasAnyRightLeg = outJoints[14].HasValue || outJoints[15].HasValue || outJoints[16].HasValue;
        if (!hasAnyRightLeg)
        {
            var rHip = hipsPos + right * (h * 0.085f);
            var rKnee = rHip - up * (h * 0.23f);
            var rFoot = rKnee - up * (h * 0.22f);
            outJoints[14] = rHip;
            outJoints[15] = rKnee;
            outJoints[16] = rFoot;
        }

        return true;
    }

    internal static void ComputeJointAlignedBox(
        Vector3 headPos,
        float avatarHeight,
        Vector3 right,
        Vector3 up,
        Vector3?[] joints,
        bool hasRealBodyBones,
        out Vector3 center,
        out float width,
        out float height)
    {
        var h = Math.Clamp(float.IsFinite(avatarHeight) ? avatarHeight : 1.68f, 0.45f, 4.0f);
        var crownPad = Math.Clamp(h * 0.11f, 0.08f, 0.28f);
        var footPad = Math.Clamp(h * 0.07f, 0.05f, 0.18f);
        var sidePad = Math.Clamp(h * 0.11f, 0.08f, 0.28f);

        if (!hasRealBodyBones)
        {
            height = Math.Clamp(h * 1.14f, 0.55f, 4.4f);
            width = height * 0.54f;
            center = headPos - up * (height * 0.38f);
            return;
        }

        var minX = float.PositiveInfinity;
        var maxX = float.NegativeInfinity;
        var minY = float.PositiveInfinity;
        var maxY = float.NegativeInfinity;

        for (var i = 0; i < joints.Length; i++)
        {
            if (joints[i] is not { } jointPos) continue;
            var d = jointPos - headPos;
            var px = Vector3.Dot(d, right);
            var py = Vector3.Dot(d, up);
            if (px < minX) minX = px;
            if (px > maxX) maxX = px;
            if (py < minY) minY = py;
            if (py > maxY) maxY = py;
        }

        if (!float.IsFinite(minX) || !float.IsFinite(maxX) || !float.IsFinite(minY) || !float.IsFinite(maxY))
        {
            height = Math.Clamp(h * 1.14f, 0.55f, 4.4f);
            width = height * 0.54f;
            center = headPos - up * (height * 0.38f);
            return;
        }

        minX -= sidePad;
        maxX += sidePad;
        minY -= footPad;
        maxY += crownPad;

        var rawW = maxX - minX;
        var rawH = maxY - minY;

        var minH = Math.Max(0.45f, h * 0.34f);
        var maxH = Math.Clamp(h * 1.45f, 0.9f, 5.0f);
        height = Math.Clamp(rawH, minH, maxH);

        var minW = Math.Clamp(h * 0.32f, 0.28f, 1.6f);
        var maxW = Math.Clamp(h * 1.35f, 0.85f, 4.8f);
        width = Math.Clamp(MathF.Max(rawW, height * 0.38f), minW, maxW);

        var midX = (minX + maxX) * 0.5f;
        var midY = (minY + maxY) * 0.5f;
        center = headPos + right * midX + up * midY;
    }

    internal static int MatchBoneSlot(string rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName)) return -1;
        var n = rawName.Trim().ToLowerInvariant();
        if (n.Contains("thumb") || n.Contains("index") || n.Contains("middle") || n.Contains("ring")
            || n.Contains("pinky") || n.Contains("little") || n.Contains("toe") || n.Contains("eye")
            || n.Contains("jaw") || n.Contains("twist") || n.Contains("target") || n.Contains("ik")
            || n.Contains("pole") || n.EndsWith("end") || n.Contains("_end") || n.Contains("nub")
            || n.Contains("collider") || n.Contains("trigger") || n.Contains("clavicle")
            || n.Contains("collar") || n.Contains("scapula") || n.Contains("roll") || n.Contains("helper")
            || n.Contains("attach") || n.Contains("holster") || n.Contains("mount") || n.Contains("grip")
            || n.Contains("skirt") || n.Contains("hair") || n.Contains("tail") || n.Contains("wing")
            || n.Contains("cape") || n.Contains("spring") || n.Contains("jiggle") || n.Contains("breast")
            || n.Contains("boob") || n.Contains("ear") || n.Contains("cheek") || n.Contains("tongue"))
            return -1;

        var isLeft = n.Contains("left") || n.Contains("_l_") || n.Contains(".l") || n.EndsWith("_l")
            || n.EndsWith("-l") || n.StartsWith("l_") || n.StartsWith("l-") || n.Contains(" l ")
            || n.EndsWith(" l") || n.StartsWith("l ") || n.Contains(":l_") || n.Contains("_l.")
            || n.EndsWith("_lf") || n.EndsWith(".lf") || n.EndsWith("-lf") || n.EndsWith(" lf")
            || n.Contains("_lf_") || n.StartsWith("lf_") || n.StartsWith("lf-")
            || n.EndsWith("armlf") || n.EndsWith("handlf") || n.EndsWith("leglf") || n.EndsWith("footlf")
            || n.EndsWith("thighlf") || n.EndsWith("kneelf") || n.EndsWith("calflf");

        var isRight = !isLeft && (n.Contains("right") || n.Contains("_r_") || n.Contains(".r") || n.EndsWith("_r")
            || n.EndsWith("-r") || n.StartsWith("r_") || n.StartsWith("r-") || n.Contains(" r ")
            || n.EndsWith(" r") || n.StartsWith("r ") || n.Contains(":r_") || n.Contains("_r.")
            || n.EndsWith("_rt") || n.EndsWith(".rt") || n.EndsWith("-rt") || n.EndsWith(" rt")
            || n.Contains("_rt_") || n.StartsWith("rt_") || n.StartsWith("rt-")
            || n.EndsWith("armrt") || n.EndsWith("handrt") || n.EndsWith("legrt") || n.EndsWith("footrt")
            || n.EndsWith("thighrt") || n.EndsWith("kneert") || n.EndsWith("calfrt"));

        if (!isLeft && !isRight)
        {
            if (n.Contains("hips") || n == "hip" || n.EndsWith(":hips") || n.EndsWith(".hips")
                || n.Contains("pelvis") || n == "j_bip_c_hips") return 0;
            if (n.Contains("upperchest") || n.Contains("upper_chest") || n.Contains("chest")
                || n.Contains("spine2") || n.Contains("spine_2") || n.Contains("spine_02") || n.Contains("spine02")
                || n.Contains("spine3") || n.Contains("spine_3") || n.Contains("spine_03") || n.Contains("spine03")
                || n.Contains("thorax") || n == "torso" || n == "j_bip_c_chest" || n == "j_bip_c_upperchest"
                || n.Contains("upperbody") || n.Contains("upper_body")) return 2;
            if (n.Contains("spine") || n == "j_bip_c_spine") return 1;
            if (n.Contains("neck") || n == "j_bip_c_neck") return 3;
            if (n.Contains("head") || n.Contains("skull") || n == "j_bip_c_head") return 4;
            return -1;
        }

        if (isLeft)
        {
            if (n.Contains("upperarm") || n.Contains("upper_arm") || n.Contains("bicep") || n.Contains("uparm")
                || (n.Contains("arm") && !n.Contains("fore") && !n.Contains("lower") && !n.Contains("sub"))) return 5;
            if (n.Contains("lowerarm") || n.Contains("lower_arm") || n.Contains("forearm") || n.Contains("fore_arm")
                || n.Contains("elbow")) return 6;
            if (n.Contains("hand") || n.Contains("wrist")) return 7;
            if (n.Contains("upperleg") || n.Contains("upper_leg") || n.Contains("thigh") || n.Contains("upleg")
                || (n.Contains("hip") && !n.Contains("hips"))) return 11;
            if (n.Contains("lowerleg") || n.Contains("lower_leg") || n.Contains("calf") || n.Contains("shin")
                || n.Contains("knee") || (n.Contains("leg") && !n.Contains("up"))) return 12;
            if (n.Contains("foot") || n.Contains("ankle")) return 13;
        }
        else
        {
            if (n.Contains("upperarm") || n.Contains("upper_arm") || n.Contains("bicep") || n.Contains("uparm")
                || (n.Contains("arm") && !n.Contains("fore") && !n.Contains("lower") && !n.Contains("sub"))) return 8;
            if (n.Contains("lowerarm") || n.Contains("lower_arm") || n.Contains("forearm") || n.Contains("fore_arm")
                || n.Contains("elbow")) return 9;
            if (n.Contains("hand") || n.Contains("wrist")) return 10;
            if (n.Contains("upperleg") || n.Contains("upper_leg") || n.Contains("thigh") || n.Contains("upleg")
                || (n.Contains("hip") && !n.Contains("hips"))) return 14;
            if (n.Contains("lowerleg") || n.Contains("lower_leg") || n.Contains("calf") || n.Contains("shin")
                || n.Contains("knee") || (n.Contains("leg") && !n.Contains("up"))) return 15;
            if (n.Contains("foot") || n.Contains("ankle")) return 16;
        }

        return -1;
    }
}
