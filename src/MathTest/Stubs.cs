// Stand-ins for the UnityEngine types UnityMath.cs converts to and from (same field layout), and
// for the mod's Clock. Only the conversions use them; nothing here does any math.
namespace UnityEngine
{
    public struct Vector2 { public float x, y; }
    public struct Vector3 { public float x, y, z; }
    public struct Vector4 { public float x, y, z, w; }
    public struct Quaternion { public float x, y, z, w; }
    public struct Matrix4x4 { public float m00, m10, m20, m30, m01, m11, m21, m31, m02, m12, m22, m32, m03, m13, m23, m33; }
}

namespace CustomAvatars
{
    public static class Clock { public static float Dt = 1f / 90f; }
}
