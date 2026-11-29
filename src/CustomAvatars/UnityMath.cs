using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

// Allocation-free stand-ins for Unity's math types, for all code in the CustomAvatars namespaces.
//
// In this game's interop assemblies every Unity math member is a wrapper that calls the il2cpp
// method through il2cpp_runtime_invoke, which boxes any value-type result on the il2cpp heap:
// `Quaternion * Quaternion`, `Vector3 + Vector3`, `Vector3.up`, `.magnitude`, `Mathf.Sin`, even
// `new Vector3(x, y, z)`. With avatars shown the mod did tens of thousands of them per second,
// about 12 MB/s of il2cpp garbage, and the Boehm collector stopped the game for 110 ms several
// times a minute (0.9.0 logs). These types have the same names, the same memory layout and the
// same conventions as Unity's, are plain managed code, and convert implicitly to and from the
// Unity types (a reinterpretation of the same bytes) wherever a Unity API takes or returns one.
// Code in namespace CustomAvatars (and its sub-namespaces) finds these before the
// `using UnityEngine;` ones, so the solvers did not need rewriting.
//
// Conventions kept exactly as Unity's: Quaternion is (x, y, z, w); q1 * q2 applies q2 first;
// Euler angles are degrees applied in the order Z, X, Y (Quaternion.Euler(x, y, z) =
// AngleAxis(y, up) * AngleAxis(x, right) * AngleAxis(z, forward)); Matrix4x4 is stored column
// by column (m00, m10, m20, m30, m01, ...) and multiplies column vectors. src/MathTest checks
// them against values computed by hand and by Unity's published formulas.

namespace CustomAvatars
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Vector2
    {
        public float x, y;
        public Vector2(float x, float y) { this.x = x; this.y = y; }
        public float magnitude => MathF.Sqrt(x * x + y * y);
        public float sqrMagnitude => x * x + y * y;
        public static Vector2 zero => default;
        public static Vector2 one => new Vector2(1f, 1f);
        public static Vector2 operator +(Vector2 a, Vector2 b) => new Vector2(a.x + b.x, a.y + b.y);
        public static Vector2 operator -(Vector2 a, Vector2 b) => new Vector2(a.x - b.x, a.y - b.y);
        public static Vector2 operator *(Vector2 a, float d) => new Vector2(a.x * d, a.y * d);
        public static Vector2 operator /(Vector2 a, float d) => new Vector2(a.x / d, a.y / d);
        public static float Dot(Vector2 a, Vector2 b) => a.x * b.x + a.y * b.y;
        public static implicit operator UnityEngine.Vector2(Vector2 v) => Unsafe.As<Vector2, UnityEngine.Vector2>(ref v);
        public static implicit operator Vector2(UnityEngine.Vector2 v) => Unsafe.As<UnityEngine.Vector2, Vector2>(ref v);
        public override string ToString() => $"({x:F2}, {y:F2})";
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Vector4
    {
        public float x, y, z, w;
        public Vector4(float x, float y, float z, float w) { this.x = x; this.y = y; this.z = z; this.w = w; }
        public float this[int i]
        {
            get { switch (i) { case 0: return x; case 1: return y; case 2: return z; case 3: return w; default: throw new IndexOutOfRangeException(); } }
            set { switch (i) { case 0: x = value; break; case 1: y = value; break; case 2: z = value; break; case 3: w = value; break; default: throw new IndexOutOfRangeException(); } }
        }
        public static Vector4 zero => default;
        public static implicit operator Vector4(Vector3 v) => new Vector4(v.x, v.y, v.z, 0f);
        public static implicit operator Vector3(Vector4 v) => new Vector3(v.x, v.y, v.z);
        public static implicit operator UnityEngine.Vector4(Vector4 v) => Unsafe.As<Vector4, UnityEngine.Vector4>(ref v);
        public static implicit operator Vector4(UnityEngine.Vector4 v) => Unsafe.As<UnityEngine.Vector4, Vector4>(ref v);
        public static Vector4 operator *(Vector4 a, float d) => new Vector4(a.x * d, a.y * d, a.z * d, a.w * d);
        public static Vector4 operator +(Vector4 a, Vector4 b) => new Vector4(a.x + b.x, a.y + b.y, a.z + b.z, a.w + b.w);
        public static Vector4 operator -(Vector4 a, Vector4 b) => new Vector4(a.x - b.x, a.y - b.y, a.z - b.z, a.w - b.w);
        public override string ToString() => $"({x:F2}, {y:F2}, {z:F2}, {w:F2})";
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Vector3 : IEquatable<Vector3>
    {
        public const float kEpsilon = 1e-5f;
        public const float kEpsilonNormalSqrt = 1e-15f;
        public float x, y, z;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
        public Vector3(float x, float y) { this.x = x; this.y = y; z = 0f; }

        public float this[int i]
        {
            get { switch (i) { case 0: return x; case 1: return y; case 2: return z; default: throw new IndexOutOfRangeException(); } }
            set { switch (i) { case 0: x = value; break; case 1: y = value; break; case 2: z = value; break; default: throw new IndexOutOfRangeException(); } }
        }

        public static Vector3 zero => default;
        public static Vector3 one => new Vector3(1f, 1f, 1f);
        public static Vector3 up => new Vector3(0f, 1f, 0f);
        public static Vector3 down => new Vector3(0f, -1f, 0f);
        public static Vector3 left => new Vector3(-1f, 0f, 0f);
        public static Vector3 right => new Vector3(1f, 0f, 0f);
        public static Vector3 forward => new Vector3(0f, 0f, 1f);
        public static Vector3 back => new Vector3(0f, 0f, -1f);
        public static Vector3 positiveInfinity => new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
        public static Vector3 negativeInfinity => new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);

        public float magnitude => MathF.Sqrt(x * x + y * y + z * z);
        public float sqrMagnitude => x * x + y * y + z * z;
        public Vector3 normalized => Normalize(this);
        public void Normalize() => this = Normalize(this);
        public void Set(float nx, float ny, float nz) { x = nx; y = ny; z = nz; }
        public void Scale(Vector3 s) { x *= s.x; y *= s.y; z *= s.z; }

        public static float Magnitude(Vector3 v) => v.magnitude;
        public static float SqrMagnitude(Vector3 v) => v.sqrMagnitude;
        public static Vector3 Normalize(Vector3 v) { var m = v.magnitude; return m > kEpsilon ? v / m : zero; }
        public static float Dot(Vector3 a, Vector3 b) => a.x * b.x + a.y * b.y + a.z * b.z;
        public static Vector3 Cross(Vector3 a, Vector3 b) => new Vector3(a.y * b.z - a.z * b.y, a.z * b.x - a.x * b.z, a.x * b.y - a.y * b.x);
        public static float Distance(Vector3 a, Vector3 b) => (a - b).magnitude;
        public static Vector3 Scale(Vector3 a, Vector3 b) => new Vector3(a.x * b.x, a.y * b.y, a.z * b.z);
        public static Vector3 Min(Vector3 a, Vector3 b) => new Vector3(MathF.Min(a.x, b.x), MathF.Min(a.y, b.y), MathF.Min(a.z, b.z));
        public static Vector3 Max(Vector3 a, Vector3 b) => new Vector3(MathF.Max(a.x, b.x), MathF.Max(a.y, b.y), MathF.Max(a.z, b.z));
        public static Vector3 Lerp(Vector3 a, Vector3 b, float t) { t = Mathf.Clamp01(t); return new Vector3(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t, a.z + (b.z - a.z) * t); }
        public static Vector3 LerpUnclamped(Vector3 a, Vector3 b, float t) => new Vector3(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t, a.z + (b.z - a.z) * t);
        public static Vector3 MoveTowards(Vector3 current, Vector3 target, float maxDistanceDelta)
        {
            var d = target - current;
            var sq = d.sqrMagnitude;
            if (sq == 0f || (maxDistanceDelta >= 0f && sq <= maxDistanceDelta * maxDistanceDelta)) return target;
            var dist = MathF.Sqrt(sq);
            return current + d / dist * maxDistanceDelta;
        }
        public static Vector3 ClampMagnitude(Vector3 v, float max) { var sq = v.sqrMagnitude; if (sq > max * max) { var m = MathF.Sqrt(sq); return v / m * max; } return v; }
        public static Vector3 Project(Vector3 v, Vector3 onNormal) { var sq = Dot(onNormal, onNormal); if (sq < Mathf.Epsilon) return zero; return onNormal * (Dot(v, onNormal) / sq); }
        public static Vector3 ProjectOnPlane(Vector3 v, Vector3 n) { var sq = Dot(n, n); if (sq < Mathf.Epsilon) return v; return v - n * (Dot(v, n) / sq); }
        public static Vector3 Reflect(Vector3 dir, Vector3 n) => -2f * Dot(n, dir) * n + dir;
        public static float Angle(Vector3 from, Vector3 to)
        {
            var den = MathF.Sqrt(from.sqrMagnitude * to.sqrMagnitude);
            if (den < kEpsilonNormalSqrt) return 0f;
            var dot = Mathf.Clamp(Dot(from, to) / den, -1f, 1f);
            return MathF.Acos(dot) * Mathf.Rad2Deg;
        }
        public static float SignedAngle(Vector3 from, Vector3 to, Vector3 axis)
        {
            var a = Angle(from, to);
            var c = Cross(from, to);
            var s = Mathf.Sign(axis.x * c.x + axis.y * c.y + axis.z * c.z);
            return a * s;
        }
        public static Vector3 Slerp(Vector3 a, Vector3 b, float t) => SlerpUnclamped(a, b, Mathf.Clamp01(t));
        public static Vector3 SlerpUnclamped(Vector3 a, Vector3 b, float t)
        {
            // Unity's vector slerp: the direction turns along the great circle, the length is interpolated.
            var la = a.magnitude; var lb = b.magnitude;
            if (la < kEpsilon || lb < kEpsilon) return LerpUnclamped(a, b, t);
            var na = a / la; var nb = b / lb;
            var dot = Mathf.Clamp(Dot(na, nb), -1f, 1f);
            var theta = MathF.Acos(dot) * t;
            var rel = nb - na * dot;
            if (rel.sqrMagnitude < 1e-12f) return LerpUnclamped(a, b, t);
            rel = rel.normalized;
            var dir = na * MathF.Cos(theta) + rel * MathF.Sin(theta);
            return dir * (la + (lb - la) * t);
        }
        public static Vector3 RotateTowards(Vector3 current, Vector3 target, float maxRadians, float maxMagnitude)
        {
            var lc = current.magnitude; var lt = target.magnitude;
            if (lc > kEpsilon && lt > kEpsilon)
            {
                var cd = current / lc; var td = target / lt;
                var dot = Dot(cd, td);
                if (dot > 1f - kEpsilon) return MoveTowards(current, target, maxMagnitude);
                if (dot < -1f + kEpsilon)
                {
                    var axis = Cross(cd, right);
                    if (axis.sqrMagnitude < kEpsilon) axis = Cross(cd, up);
                    var r = Quaternion.AngleAxis(maxRadians * Mathf.Rad2Deg, axis.normalized) * cd;
                    return r * Mathf.MoveTowards(lc, lt, maxMagnitude);
                }
                var angle = MathF.Acos(dot);
                var q = Quaternion.AngleAxis(MathF.Min(maxRadians, angle) * Mathf.Rad2Deg, Cross(cd, td).normalized);
                return (q * cd) * Mathf.MoveTowards(lc, lt, maxMagnitude);
            }
            return MoveTowards(current, target, maxMagnitude);
        }
        public static void OrthoNormalize(ref Vector3 normal, ref Vector3 tangent)
        {
            normal = Normalize(normal);
            tangent = Normalize(tangent - Project(tangent, normal));
        }
        public static Vector3 SmoothDamp(Vector3 current, Vector3 target, ref Vector3 velocity, float smoothTime, float maxSpeed, float deltaTime)
        {
            var vx = velocity.x; var vy = velocity.y; var vz = velocity.z;
            var r = new Vector3(Mathf.SmoothDamp(current.x, target.x, ref vx, smoothTime, maxSpeed, deltaTime),
                                Mathf.SmoothDamp(current.y, target.y, ref vy, smoothTime, maxSpeed, deltaTime),
                                Mathf.SmoothDamp(current.z, target.z, ref vz, smoothTime, maxSpeed, deltaTime));
            velocity = new Vector3(vx, vy, vz);
            return r;
        }
        public static Vector3 SmoothDamp(Vector3 current, Vector3 target, ref Vector3 velocity, float smoothTime) => SmoothDamp(current, target, ref velocity, smoothTime, float.PositiveInfinity, Clock.Dt);

        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static Vector3 operator +(Vector3 a, Vector3 b) => new Vector3(a.x + b.x, a.y + b.y, a.z + b.z);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static Vector3 operator -(Vector3 a, Vector3 b) => new Vector3(a.x - b.x, a.y - b.y, a.z - b.z);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static Vector3 operator -(Vector3 a) => new Vector3(-a.x, -a.y, -a.z);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static Vector3 operator *(Vector3 a, float d) => new Vector3(a.x * d, a.y * d, a.z * d);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static Vector3 operator *(float d, Vector3 a) => new Vector3(a.x * d, a.y * d, a.z * d);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static Vector3 operator /(Vector3 a, float d) => new Vector3(a.x / d, a.y / d, a.z / d);
        public static bool operator ==(Vector3 a, Vector3 b) { var dx = a.x - b.x; var dy = a.y - b.y; var dz = a.z - b.z; return dx * dx + dy * dy + dz * dz < kEpsilon * kEpsilon; }
        public static bool operator !=(Vector3 a, Vector3 b) => !(a == b);
        public bool Equals(Vector3 o) => x == o.x && y == o.y && z == o.z;
        public override bool Equals(object o) => o is Vector3 v && Equals(v);
        public override int GetHashCode() => x.GetHashCode() ^ (y.GetHashCode() << 2) ^ (z.GetHashCode() >> 2);
        public override string ToString() => $"({x:F2}, {y:F2}, {z:F2})";
        public string ToString(string format) => $"({x.ToString(format)}, {y.ToString(format)}, {z.ToString(format)})";

        public static implicit operator UnityEngine.Vector3(Vector3 v) => Unsafe.As<Vector3, UnityEngine.Vector3>(ref v);
        public static implicit operator Vector3(UnityEngine.Vector3 v) => Unsafe.As<UnityEngine.Vector3, Vector3>(ref v);
        public static implicit operator Vector3(Vector2 v) => new Vector3(v.x, v.y, 0f);
        public static implicit operator Vector2(Vector3 v) => new Vector2(v.x, v.y);
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Quaternion : IEquatable<Quaternion>
    {
        public const float kEpsilon = 1e-6f;
        public float x, y, z, w;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Quaternion(float x, float y, float z, float w) { this.x = x; this.y = y; this.z = z; this.w = w; }

        public float this[int i]
        {
            get { switch (i) { case 0: return x; case 1: return y; case 2: return z; case 3: return w; default: throw new IndexOutOfRangeException(); } }
            set { switch (i) { case 0: x = value; break; case 1: y = value; break; case 2: z = value; break; case 3: w = value; break; default: throw new IndexOutOfRangeException(); } }
        }

        public static Quaternion identity => new Quaternion(0f, 0f, 0f, 1f);
        public void Set(float nx, float ny, float nz, float nw) { x = nx; y = ny; z = nz; w = nw; }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Quaternion operator *(Quaternion l, Quaternion r) => new Quaternion(
            l.w * r.x + l.x * r.w + l.y * r.z - l.z * r.y,
            l.w * r.y + l.y * r.w + l.z * r.x - l.x * r.z,
            l.w * r.z + l.z * r.w + l.x * r.y - l.y * r.x,
            l.w * r.w - l.x * r.x - l.y * r.y - l.z * r.z);

        /// <summary>Unity's Quaternion * Vector3 (UnityCsReference Quaternion.cs), term for term.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 operator *(Quaternion q, Vector3 p)
        {
            float x2 = q.x * 2f, y2 = q.y * 2f, z2 = q.z * 2f;
            float xx = q.x * x2, yy = q.y * y2, zz = q.z * z2;
            float xy = q.x * y2, xz = q.x * z2, yz = q.y * z2;
            float wx = q.w * x2, wy = q.w * y2, wz = q.w * z2;
            return new Vector3(
                (1f - (yy + zz)) * p.x + (xy - wz) * p.y + (xz + wy) * p.z,
                (xy + wz) * p.x + (1f - (xx + zz)) * p.y + (yz - wx) * p.z,
                (xz - wy) * p.x + (yz + wx) * p.y + (1f - (xx + yy)) * p.z);
        }

        public static float Dot(Quaternion a, Quaternion b) => a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w;
        private static bool IsEqualUsingDot(float dot) => dot > 1f - kEpsilon;
        public static bool operator ==(Quaternion a, Quaternion b) => IsEqualUsingDot(Dot(a, b));
        public static bool operator !=(Quaternion a, Quaternion b) => !(a == b);
        public static float Angle(Quaternion a, Quaternion b) { var d = MathF.Min(MathF.Abs(Dot(a, b)), 1f); return IsEqualUsingDot(d) ? 0f : MathF.Acos(d) * 2f * Mathf.Rad2Deg; }

        public static Quaternion Normalize(Quaternion q)
        {
            var m = MathF.Sqrt(Dot(q, q));
            if (m < Mathf.Epsilon) return identity;
            return new Quaternion(q.x / m, q.y / m, q.z / m, q.w / m);
        }
        public Quaternion normalized => Normalize(this);
        public void Normalize() => this = Normalize(this);

        public static Quaternion Inverse(Quaternion q)
        {
            var n = Dot(q, q);
            if (n < Mathf.Epsilon) return identity;
            var i = 1f / n;
            return new Quaternion(-q.x * i, -q.y * i, -q.z * i, q.w * i);
        }

        public static Quaternion AngleAxis(float angle, Vector3 axis)
        {
            var m = axis.magnitude;
            if (m < Vector3.kEpsilon) return identity;
            var half = angle * Mathf.Deg2Rad * 0.5f;
            var s = MathF.Sin(half) / m;
            return new Quaternion(axis.x * s, axis.y * s, axis.z * s, MathF.Cos(half));
        }

        public void ToAngleAxis(out float angle, out Vector3 axis)
        {
            var q = Normalize(this);
            var ww = Mathf.Clamp(q.w, -1f, 1f);
            angle = 2f * MathF.Acos(ww) * Mathf.Rad2Deg;
            var s = MathF.Sqrt(1f - ww * ww);
            axis = s < 1e-6f ? new Vector3(1f, 0f, 0f) : new Vector3(q.x / s, q.y / s, q.z / s);
        }

        /// <summary>Rotation matrix entries, row r column c, of a unit quaternion.</summary>
        private static void ToBasis(Quaternion q, out Vector3 c0, out Vector3 c1, out Vector3 c2)
        {
            float x2 = q.x * 2f, y2 = q.y * 2f, z2 = q.z * 2f;
            float xx = q.x * x2, yy = q.y * y2, zz = q.z * z2;
            float xy = q.x * y2, xz = q.x * z2, yz = q.y * z2;
            float wx = q.w * x2, wy = q.w * y2, wz = q.w * z2;
            c0 = new Vector3(1f - (yy + zz), xy + wz, xz - wy);
            c1 = new Vector3(xy - wz, 1f - (xx + zz), yz + wx);
            c2 = new Vector3(xz + wy, yz - wx, 1f - (xx + yy));
        }

        /// <summary>The unit quaternion of an orthonormal basis given as columns (standard trace method).</summary>
        public static Quaternion FromBasis(Vector3 c0, Vector3 c1, Vector3 c2)
        {
            float m00 = c0.x, m10 = c0.y, m20 = c0.z, m01 = c1.x, m11 = c1.y, m21 = c1.z, m02 = c2.x, m12 = c2.y, m22 = c2.z;
            var tr = m00 + m11 + m22;
            Quaternion q;
            if (tr > 0f)
            {
                var s = MathF.Sqrt(tr + 1f) * 2f;
                q = new Quaternion((m21 - m12) / s, (m02 - m20) / s, (m10 - m01) / s, 0.25f * s);
            }
            else if (m00 > m11 && m00 > m22)
            {
                var s = MathF.Sqrt(1f + m00 - m11 - m22) * 2f;
                q = new Quaternion(0.25f * s, (m01 + m10) / s, (m02 + m20) / s, (m21 - m12) / s);
            }
            else if (m11 > m22)
            {
                var s = MathF.Sqrt(1f + m11 - m00 - m22) * 2f;
                q = new Quaternion((m01 + m10) / s, 0.25f * s, (m12 + m21) / s, (m02 - m20) / s);
            }
            else
            {
                var s = MathF.Sqrt(1f + m22 - m00 - m11) * 2f;
                q = new Quaternion((m02 + m20) / s, (m12 + m21) / s, 0.25f * s, (m10 - m01) / s);
            }
            return Normalize(q);
        }

        public static Quaternion FromToRotation(Vector3 from, Vector3 to)
        {
            var f = from.normalized; var t = to.normalized;
            if (f.sqrMagnitude < 1e-12f || t.sqrMagnitude < 1e-12f) return identity;
            var d = Vector3.Dot(f, t);
            if (d >= 1f - 1e-6f) return identity;
            if (d <= -1f + 1e-6f)
            {
                var axis = Vector3.Cross(Vector3.right, f);
                if (axis.sqrMagnitude < 1e-6f) axis = Vector3.Cross(Vector3.up, f);
                return AngleAxis(180f, axis.normalized);
            }
            var c = Vector3.Cross(f, t);
            var s = MathF.Sqrt((1f + d) * 2f);
            return Normalize(new Quaternion(c.x / s, c.y / s, c.z / s, s * 0.5f));
        }

        public static Quaternion LookRotation(Vector3 forward) => LookRotation(forward, Vector3.up);
        public static Quaternion LookRotation(Vector3 forward, Vector3 upwards)
        {
            var f = forward.normalized;
            if (f.sqrMagnitude < 1e-12f) return identity;
            var r = Vector3.Cross(upwards, f);
            if (r.sqrMagnitude < 1e-12f) return FromToRotation(Vector3.forward, f);
            r = r.normalized;
            var u = Vector3.Cross(f, r);
            return FromBasis(r, u, f);
        }
        public void SetLookRotation(Vector3 view, Vector3 up) => this = LookRotation(view, up);
        public void SetFromToRotation(Vector3 from, Vector3 to) => this = FromToRotation(from, to);

        public static Quaternion Slerp(Quaternion a, Quaternion b, float t) => SlerpUnclamped(a, b, Mathf.Clamp01(t));
        public static Quaternion SlerpUnclamped(Quaternion a, Quaternion b, float t)
        {
            var d = Dot(a, b);
            if (d < 0f) { b = new Quaternion(-b.x, -b.y, -b.z, -b.w); d = -d; }
            if (d > 0.9995f) return Normalize(new Quaternion(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t, a.z + (b.z - a.z) * t, a.w + (b.w - a.w) * t));
            var theta = MathF.Acos(Mathf.Clamp(d, -1f, 1f));
            var sin = MathF.Sin(theta);
            var wa = MathF.Sin((1f - t) * theta) / sin;
            var wb = MathF.Sin(t * theta) / sin;
            return Normalize(new Quaternion(a.x * wa + b.x * wb, a.y * wa + b.y * wb, a.z * wa + b.z * wb, a.w * wa + b.w * wb));
        }
        public static Quaternion Lerp(Quaternion a, Quaternion b, float t) => LerpUnclamped(a, b, Mathf.Clamp01(t));
        public static Quaternion LerpUnclamped(Quaternion a, Quaternion b, float t)
        {
            if (Dot(a, b) < 0f) b = new Quaternion(-b.x, -b.y, -b.z, -b.w);
            return Normalize(new Quaternion(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t, a.z + (b.z - a.z) * t, a.w + (b.w - a.w) * t));
        }
        public static Quaternion RotateTowards(Quaternion from, Quaternion to, float maxDegreesDelta)
        {
            var angle = Angle(from, to);
            if (angle == 0f) return to;
            return SlerpUnclamped(from, to, MathF.Min(1f, maxDegreesDelta / angle));
        }

        /// <summary>Unity's Euler convention: degrees, applied Z first, then X, then Y.</summary>
        public static Quaternion Euler(float ex, float ey, float ez)
        {
            float hx = ex * Mathf.Deg2Rad * 0.5f, hy = ey * Mathf.Deg2Rad * 0.5f, hz = ez * Mathf.Deg2Rad * 0.5f;
            float sx = MathF.Sin(hx), cx = MathF.Cos(hx), sy = MathF.Sin(hy), cy = MathF.Cos(hy), sz = MathF.Sin(hz), cz = MathF.Cos(hz);
            var qx = new Quaternion(sx, 0f, 0f, cx);
            var qy = new Quaternion(0f, sy, 0f, cy);
            var qz = new Quaternion(0f, 0f, sz, cz);
            return qy * qx * qz;
        }
        public static Quaternion Euler(Vector3 e) => Euler(e.x, e.y, e.z);

        public Vector3 eulerAngles
        {
            get
            {
                ToBasis(Normalize(this), out var c0, out var c1, out var c2);
                // Matrix entries m[row][col]: c0 = column 0 and so on. R = Ry * Rx * Rz.
                float m12 = c2.y;
                float ex, ey, ez;
                var sx = Mathf.Clamp(-m12, -1f, 1f);
                ex = MathF.Asin(sx);
                if (MathF.Abs(sx) < 0.9999999f)
                {
                    ey = MathF.Atan2(c2.x, c2.z);   // m02, m22
                    ez = MathF.Atan2(c0.y, c1.y);   // m10, m11
                }
                else
                {
                    // Gimbal lock: z is folded into y, as Unity does.
                    ey = MathF.Atan2(-c0.z, c0.x);   // -m20, m00
                    ez = 0f;
                }
                return MakePositive(new Vector3(ex * Mathf.Rad2Deg, ey * Mathf.Rad2Deg, ez * Mathf.Rad2Deg));
            }
            set => this = Euler(value);
        }

        private static Vector3 MakePositive(Vector3 e)
        {
            const float negativeFlip = -0.0001f * Mathf.Rad2Deg;
            const float positiveFlip = 360f + negativeFlip;
            if (e.x < negativeFlip) e.x += 360f; else if (e.x > positiveFlip) e.x -= 360f;
            if (e.y < negativeFlip) e.y += 360f; else if (e.y > positiveFlip) e.y -= 360f;
            if (e.z < negativeFlip) e.z += 360f; else if (e.z > positiveFlip) e.z -= 360f;
            return e;
        }

        public bool Equals(Quaternion o) => x == o.x && y == o.y && z == o.z && w == o.w;
        public override bool Equals(object o) => o is Quaternion q && Equals(q);
        public override int GetHashCode() => x.GetHashCode() ^ (y.GetHashCode() << 2) ^ (z.GetHashCode() >> 2) ^ (w.GetHashCode() >> 1);
        public override string ToString() => $"({x:F5}, {y:F5}, {z:F5}, {w:F5})";

        public static implicit operator UnityEngine.Quaternion(Quaternion q) => Unsafe.As<Quaternion, UnityEngine.Quaternion>(ref q);
        public static implicit operator Quaternion(UnityEngine.Quaternion q) => Unsafe.As<UnityEngine.Quaternion, Quaternion>(ref q);
    }

    /// <summary>Unity's Matrix4x4: stored column by column, multiplying column vectors.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Matrix4x4
    {
        public float m00, m10, m20, m30, m01, m11, m21, m31, m02, m12, m22, m32, m03, m13, m23, m33;

        public Matrix4x4(Vector4 c0, Vector4 c1, Vector4 c2, Vector4 c3)
        {
            m00 = c0.x; m10 = c0.y; m20 = c0.z; m30 = c0.w;
            m01 = c1.x; m11 = c1.y; m21 = c1.z; m31 = c1.w;
            m02 = c2.x; m12 = c2.y; m22 = c2.z; m32 = c2.w;
            m03 = c3.x; m13 = c3.y; m23 = c3.z; m33 = c3.w;
        }

        public float this[int row, int col]
        {
            get => this[row + col * 4];
            set => this[row + col * 4] = value;
        }

        public unsafe float this[int i]
        {
            get { if ((uint)i > 15) throw new IndexOutOfRangeException(); fixed (float* p = &m00) return p[i]; }
            set { if ((uint)i > 15) throw new IndexOutOfRangeException(); fixed (float* p = &m00) p[i] = value; }
        }

        public static Matrix4x4 zero => default;
        public static Matrix4x4 identity => new Matrix4x4 { m00 = 1f, m11 = 1f, m22 = 1f, m33 = 1f };

        public Vector4 GetColumn(int i)
        {
            switch (i)
            {
                case 0: return new Vector4(m00, m10, m20, m30);
                case 1: return new Vector4(m01, m11, m21, m31);
                case 2: return new Vector4(m02, m12, m22, m32);
                case 3: return new Vector4(m03, m13, m23, m33);
                default: throw new IndexOutOfRangeException();
            }
        }
        public void SetColumn(int i, Vector4 c) { this[0, i] = c.x; this[1, i] = c.y; this[2, i] = c.z; this[3, i] = c.w; }
        public Vector4 GetRow(int i) => new Vector4(this[i, 0], this[i, 1], this[i, 2], this[i, 3]);
        public void SetRow(int i, Vector4 r) { this[i, 0] = r.x; this[i, 1] = r.y; this[i, 2] = r.z; this[i, 3] = r.w; }
        public Vector3 GetPosition() => new Vector3(m03, m13, m23);

        public static Matrix4x4 operator *(Matrix4x4 a, Matrix4x4 b)
        {
            Matrix4x4 r;
            r.m00 = a.m00 * b.m00 + a.m01 * b.m10 + a.m02 * b.m20 + a.m03 * b.m30;
            r.m01 = a.m00 * b.m01 + a.m01 * b.m11 + a.m02 * b.m21 + a.m03 * b.m31;
            r.m02 = a.m00 * b.m02 + a.m01 * b.m12 + a.m02 * b.m22 + a.m03 * b.m32;
            r.m03 = a.m00 * b.m03 + a.m01 * b.m13 + a.m02 * b.m23 + a.m03 * b.m33;
            r.m10 = a.m10 * b.m00 + a.m11 * b.m10 + a.m12 * b.m20 + a.m13 * b.m30;
            r.m11 = a.m10 * b.m01 + a.m11 * b.m11 + a.m12 * b.m21 + a.m13 * b.m31;
            r.m12 = a.m10 * b.m02 + a.m11 * b.m12 + a.m12 * b.m22 + a.m13 * b.m32;
            r.m13 = a.m10 * b.m03 + a.m11 * b.m13 + a.m12 * b.m23 + a.m13 * b.m33;
            r.m20 = a.m20 * b.m00 + a.m21 * b.m10 + a.m22 * b.m20 + a.m23 * b.m30;
            r.m21 = a.m20 * b.m01 + a.m21 * b.m11 + a.m22 * b.m21 + a.m23 * b.m31;
            r.m22 = a.m20 * b.m02 + a.m21 * b.m12 + a.m22 * b.m22 + a.m23 * b.m32;
            r.m23 = a.m20 * b.m03 + a.m21 * b.m13 + a.m22 * b.m23 + a.m23 * b.m33;
            r.m30 = a.m30 * b.m00 + a.m31 * b.m10 + a.m32 * b.m20 + a.m33 * b.m30;
            r.m31 = a.m30 * b.m01 + a.m31 * b.m11 + a.m32 * b.m21 + a.m33 * b.m31;
            r.m32 = a.m30 * b.m02 + a.m31 * b.m12 + a.m32 * b.m22 + a.m33 * b.m32;
            r.m33 = a.m30 * b.m03 + a.m31 * b.m13 + a.m32 * b.m23 + a.m33 * b.m33;
            return r;
        }

        public static Vector4 operator *(Matrix4x4 m, Vector4 v) => new Vector4(
            m.m00 * v.x + m.m01 * v.y + m.m02 * v.z + m.m03 * v.w,
            m.m10 * v.x + m.m11 * v.y + m.m12 * v.z + m.m13 * v.w,
            m.m20 * v.x + m.m21 * v.y + m.m22 * v.z + m.m23 * v.w,
            m.m30 * v.x + m.m31 * v.y + m.m32 * v.z + m.m33 * v.w);

        public Vector3 MultiplyPoint3x4(Vector3 p) => new Vector3(
            m00 * p.x + m01 * p.y + m02 * p.z + m03,
            m10 * p.x + m11 * p.y + m12 * p.z + m13,
            m20 * p.x + m21 * p.y + m22 * p.z + m23);

        public Vector3 MultiplyPoint(Vector3 p)
        {
            var v = MultiplyPoint3x4(p);
            var w = m30 * p.x + m31 * p.y + m32 * p.z + m33;
            w = 1f / w;
            return v * w;
        }

        public Vector3 MultiplyVector(Vector3 v) => new Vector3(
            m00 * v.x + m01 * v.y + m02 * v.z,
            m10 * v.x + m11 * v.y + m12 * v.z,
            m20 * v.x + m21 * v.y + m22 * v.z);

        public Matrix4x4 transpose => new Matrix4x4 { m00 = m00, m01 = m10, m02 = m20, m03 = m30, m10 = m01, m11 = m11, m12 = m21, m13 = m31, m20 = m02, m21 = m12, m22 = m22, m23 = m32, m30 = m03, m31 = m13, m32 = m23, m33 = m33 };
        public static Matrix4x4 Transpose(Matrix4x4 m) => m.transpose;

        public float determinant
        {
            get
            {
                var inv = Cofactors(this, out var det);
                return det;
            }
        }

        public Matrix4x4 inverse => Inverse(this);

        /// <summary>
        /// The full (general) inverse, worked in double precision and rounded once at the end;
        /// the zero matrix when the determinant is zero (as Unity returns). 0.9.2 worked it in
        /// float, which on a bone with a small scale far from the origin (a centimetre rig: local
        /// units 100 times world units) lost millimetres against Unity's.
        /// </summary>
        public static Matrix4x4 Inverse(Matrix4x4 m)
        {
            double a00 = m.m00, a01 = m.m01, a02 = m.m02, a03 = m.m03;
            double a10 = m.m10, a11 = m.m11, a12 = m.m12, a13 = m.m13;
            double a20 = m.m20, a21 = m.m21, a22 = m.m22, a23 = m.m23;
            double a30 = m.m30, a31 = m.m31, a32 = m.m32, a33 = m.m33;
            double b00 = a00 * a11 - a01 * a10, b01 = a00 * a12 - a02 * a10, b02 = a00 * a13 - a03 * a10;
            double b03 = a01 * a12 - a02 * a11, b04 = a01 * a13 - a03 * a11, b05 = a02 * a13 - a03 * a12;
            double b06 = a20 * a31 - a21 * a30, b07 = a20 * a32 - a22 * a30, b08 = a20 * a33 - a23 * a30;
            double b09 = a21 * a32 - a22 * a31, b10 = a21 * a33 - a23 * a31, b11 = a22 * a33 - a23 * a32;
            var det = b00 * b11 - b01 * b10 + b02 * b09 + b03 * b08 - b04 * b07 + b05 * b06;
            if (det == 0.0 || double.IsNaN(det)) return zero;
            var k = 1.0 / det;
            Matrix4x4 r;
            r.m00 = (float)((a11 * b11 - a12 * b10 + a13 * b09) * k);
            r.m01 = (float)((a02 * b10 - a01 * b11 - a03 * b09) * k);
            r.m02 = (float)((a31 * b05 - a32 * b04 + a33 * b03) * k);
            r.m03 = (float)((a22 * b04 - a21 * b05 - a23 * b03) * k);
            r.m10 = (float)((a12 * b08 - a10 * b11 - a13 * b07) * k);
            r.m11 = (float)((a00 * b11 - a02 * b08 + a03 * b07) * k);
            r.m12 = (float)((a32 * b02 - a30 * b05 - a33 * b01) * k);
            r.m13 = (float)((a20 * b05 - a22 * b02 + a23 * b01) * k);
            r.m20 = (float)((a10 * b10 - a11 * b08 + a13 * b06) * k);
            r.m21 = (float)((a01 * b08 - a00 * b10 - a03 * b06) * k);
            r.m22 = (float)((a30 * b04 - a31 * b02 + a33 * b00) * k);
            r.m23 = (float)((a21 * b02 - a20 * b04 - a23 * b00) * k);
            r.m30 = (float)((a11 * b07 - a10 * b09 - a12 * b06) * k);
            r.m31 = (float)((a00 * b09 - a01 * b07 + a02 * b06) * k);
            r.m32 = (float)((a31 * b01 - a30 * b03 - a32 * b00) * k);
            r.m33 = (float)((a20 * b03 - a21 * b01 + a22 * b00) * k);
            return r;
        }

        private static Matrix4x4 Cofactors(Matrix4x4 m, out float det)
        {
            // Row-major names a[r][c] for the classic adjugate formulas.
            float a00 = m.m00, a01 = m.m01, a02 = m.m02, a03 = m.m03;
            float a10 = m.m10, a11 = m.m11, a12 = m.m12, a13 = m.m13;
            float a20 = m.m20, a21 = m.m21, a22 = m.m22, a23 = m.m23;
            float a30 = m.m30, a31 = m.m31, a32 = m.m32, a33 = m.m33;
            float b00 = a00 * a11 - a01 * a10, b01 = a00 * a12 - a02 * a10, b02 = a00 * a13 - a03 * a10;
            float b03 = a01 * a12 - a02 * a11, b04 = a01 * a13 - a03 * a11, b05 = a02 * a13 - a03 * a12;
            float b06 = a20 * a31 - a21 * a30, b07 = a20 * a32 - a22 * a30, b08 = a20 * a33 - a23 * a30;
            float b09 = a21 * a32 - a22 * a31, b10 = a21 * a33 - a23 * a31, b11 = a22 * a33 - a23 * a32;
            det = b00 * b11 - b01 * b10 + b02 * b09 + b03 * b08 - b04 * b07 + b05 * b06;
            Matrix4x4 r;
            r.m00 = a11 * b11 - a12 * b10 + a13 * b09;
            r.m01 = a02 * b10 - a01 * b11 - a03 * b09;
            r.m02 = a31 * b05 - a32 * b04 + a33 * b03;
            r.m03 = a22 * b04 - a21 * b05 - a23 * b03;
            r.m10 = a12 * b08 - a10 * b11 - a13 * b07;
            r.m11 = a00 * b11 - a02 * b08 + a03 * b07;
            r.m12 = a32 * b02 - a30 * b05 - a33 * b01;
            r.m13 = a20 * b05 - a22 * b02 + a23 * b01;
            r.m20 = a10 * b10 - a11 * b08 + a13 * b06;
            r.m21 = a01 * b08 - a00 * b10 - a03 * b06;
            r.m22 = a30 * b04 - a31 * b02 + a33 * b00;
            r.m23 = a21 * b02 - a20 * b04 - a23 * b00;
            r.m30 = a11 * b07 - a10 * b09 - a12 * b06;
            r.m31 = a00 * b09 - a01 * b07 + a02 * b06;
            r.m32 = a31 * b01 - a30 * b03 - a32 * b00;
            r.m33 = a20 * b03 - a21 * b01 + a22 * b00;
            return r;
        }

        public static Matrix4x4 TRS(Vector3 pos, Quaternion q, Vector3 s)
        {
            float x2 = q.x * 2f, y2 = q.y * 2f, z2 = q.z * 2f;
            float xx = q.x * x2, yy = q.y * y2, zz = q.z * z2;
            float xy = q.x * y2, xz = q.x * z2, yz = q.y * z2;
            float wx = q.w * x2, wy = q.w * y2, wz = q.w * z2;
            Matrix4x4 m;
            m.m00 = (1f - (yy + zz)) * s.x; m.m10 = (xy + wz) * s.x; m.m20 = (xz - wy) * s.x; m.m30 = 0f;
            m.m01 = (xy - wz) * s.y; m.m11 = (1f - (xx + zz)) * s.y; m.m21 = (yz + wx) * s.y; m.m31 = 0f;
            m.m02 = (xz + wy) * s.z; m.m12 = (yz - wx) * s.z; m.m22 = (1f - (xx + yy)) * s.z; m.m32 = 0f;
            m.m03 = pos.x; m.m13 = pos.y; m.m23 = pos.z; m.m33 = 1f;
            return m;
        }
        public void SetTRS(Vector3 pos, Quaternion q, Vector3 s) => this = TRS(pos, q, s);
        public static Matrix4x4 Translate(Vector3 v) { var m = identity; m.m03 = v.x; m.m13 = v.y; m.m23 = v.z; return m; }
        public static Matrix4x4 Scale(Vector3 v) => new Matrix4x4 { m00 = v.x, m11 = v.y, m22 = v.z, m33 = 1f };
        public static Matrix4x4 Rotate(Quaternion q) => TRS(Vector3.zero, q, Vector3.one);

        /// <summary>
        /// The scale left after taking the rotation out: the diagonal of rotation⁻¹ × the upper
        /// 3x3 (how Unity's lossyScale is defined). For a TRS matrix without shear these are the
        /// column lengths; with a negative scale one of them comes out negative, and with shear
        /// (a non-uniform scale under a rotated child) they are shorter than the column lengths.
        /// </summary>
        public Vector3 lossyScale
        {
            get
            {
                OrthoBasis(out var x, out var y, out var z);
                var c0 = new Vector3(m00, m10, m20); var c1 = new Vector3(m01, m11, m21); var c2 = new Vector3(m02, m12, m22);
                return new Vector3(Vector3.Dot(x, c0), Vector3.Dot(y, c1), Vector3.Dot(z, c2));
            }
        }

        /// <summary>
        /// The rotation of the upper 3x3 after Gram-Schmidt orthonormalisation in Unity's order
        /// (Vector3.OrthoNormalize: X kept in direction, Y made square to X, Z square to both).
        /// 0.9.2 only normalised each column, which is the same for a plain TRS matrix but turns
        /// a sheared basis (a non-uniformly scaled parent with a rotated child) by degrees.
        /// </summary>
        public Quaternion rotation
        {
            get
            {
                OrthoBasis(out var x, out var y, out var z);
                return Quaternion.FromBasis(x, y, z);
            }
        }

        /// <summary>Columns 0..2 orthonormalised as Vector3.OrthoNormalize does, in double precision.</summary>
        public void OrthoBasis(out Vector3 x, out Vector3 y, out Vector3 z)
        {
            double ux = m00, uy = m10, uz = m20, vx = m01, vy = m11, vz = m21, wx = m02, wy = m12, wz = m22;
            var mag = Math.Sqrt(ux * ux + uy * uy + uz * uz);
            if (mag > 1e-5) { ux /= mag; uy /= mag; uz /= mag; } else { ux = 1; uy = 0; uz = 0; }
            var d0 = ux * vx + uy * vy + uz * vz;
            vx -= d0 * ux; vy -= d0 * uy; vz -= d0 * uz;
            mag = Math.Sqrt(vx * vx + vy * vy + vz * vz);
            if (mag > 1e-5) { vx /= mag; vy /= mag; vz /= mag; }
            else
            {
                // Any unit vector square to X (Unity's OrthoNormalVectorFast picks by the largest component).
                if (Math.Abs(uz) > 0.7071) { var k = 1.0 / Math.Sqrt(uy * uy + uz * uz); vx = 0; vy = -uz * k; vz = uy * k; }
                else { var k = 1.0 / Math.Sqrt(ux * ux + uy * uy); vx = -uy * k; vy = ux * k; vz = 0; }
            }
            var e0 = ux * wx + uy * wy + uz * wz;
            var e1 = vx * wx + vy * wy + vz * wz;
            wx -= e0 * ux + e1 * vx; wy -= e0 * uy + e1 * vy; wz -= e0 * uz + e1 * vz;
            mag = Math.Sqrt(wx * wx + wy * wy + wz * wz);
            if (mag > 1e-5) { wx /= mag; wy /= mag; wz /= mag; }
            else { wx = uy * vz - uz * vy; wy = uz * vx - ux * vz; wz = ux * vy - uy * vx; }
            x = new Vector3((float)ux, (float)uy, (float)uz);
            y = new Vector3((float)vx, (float)vy, (float)vz);
            z = new Vector3((float)wx, (float)wy, (float)wz);
        }

        public bool isIdentity => this == identity;

        public static bool operator ==(Matrix4x4 a, Matrix4x4 b)
        {
            for (var i = 0; i < 16; i++) if (a[i] != b[i]) return false;
            return true;
        }
        public static bool operator !=(Matrix4x4 a, Matrix4x4 b) => !(a == b);
        public override bool Equals(object o) => o is Matrix4x4 m && this == m;
        public override int GetHashCode() => m00.GetHashCode() ^ m11.GetHashCode() ^ m22.GetHashCode() ^ m03.GetHashCode();

        public static implicit operator UnityEngine.Matrix4x4(Matrix4x4 m) => Unsafe.As<Matrix4x4, UnityEngine.Matrix4x4>(ref m);
        public static implicit operator Matrix4x4(UnityEngine.Matrix4x4 m) => Unsafe.As<UnityEngine.Matrix4x4, Matrix4x4>(ref m);
    }

    /// <summary>Unity's Mathf, in managed code (Unity's own is managed too, but reached through the interop wrappers here).</summary>
    public static class Mathf
    {
        public const float PI = MathF.PI;
        public const float Deg2Rad = MathF.PI / 180f;
        public const float Rad2Deg = 180f / MathF.PI;
        public const float Infinity = float.PositiveInfinity;
        public const float NegativeInfinity = float.NegativeInfinity;
        public static readonly float Epsilon = float.Epsilon;

        public static float Sin(float f) => MathF.Sin(f);
        public static float Cos(float f) => MathF.Cos(f);
        public static float Tan(float f) => MathF.Tan(f);
        public static float Asin(float f) => MathF.Asin(f);
        public static float Acos(float f) => MathF.Acos(f);
        public static float Atan(float f) => MathF.Atan(f);
        public static float Atan2(float y, float x) => MathF.Atan2(y, x);
        public static float Sqrt(float f) => MathF.Sqrt(f);
        public static float Abs(float f) => MathF.Abs(f);
        public static int Abs(int v) => Math.Abs(v);
        public static float Min(float a, float b) => a < b ? a : b;
        public static float Min(params float[] v) { var m = v.Length > 0 ? v[0] : 0f; for (var i = 1; i < v.Length; i++) if (v[i] < m) m = v[i]; return m; }
        public static int Min(int a, int b) => a < b ? a : b;
        public static float Max(float a, float b) => a > b ? a : b;
        public static float Max(params float[] v) { var m = v.Length > 0 ? v[0] : 0f; for (var i = 1; i < v.Length; i++) if (v[i] > m) m = v[i]; return m; }
        public static int Max(int a, int b) => a > b ? a : b;
        public static float Pow(float f, float p) => MathF.Pow(f, p);
        public static float Exp(float p) => MathF.Exp(p);
        public static float Log(float f) => MathF.Log(f);
        public static float Log(float f, float p) => MathF.Log(f, p);
        public static float Log10(float f) => MathF.Log10(f);
        public static float Ceil(float f) => MathF.Ceiling(f);
        public static float Floor(float f) => MathF.Floor(f);
        public static float Round(float f) => MathF.Round(f);
        public static int CeilToInt(float f) => (int)MathF.Ceiling(f);
        public static int FloorToInt(float f) => (int)MathF.Floor(f);
        public static int RoundToInt(float f) => (int)MathF.Round(f);
        public static float Sign(float f) => f >= 0f ? 1f : -1f;
        public static float Clamp(float v, float min, float max) => v < min ? min : v > max ? max : v;
        public static int Clamp(int v, int min, int max) => v < min ? min : v > max ? max : v;
        public static float Clamp01(float v) => v < 0f ? 0f : v > 1f ? 1f : v;
        public static float Lerp(float a, float b, float t) => a + (b - a) * Clamp01(t);
        public static float LerpUnclamped(float a, float b, float t) => a + (b - a) * t;
        public static float InverseLerp(float a, float b, float v) => a != b ? Clamp01((v - a) / (b - a)) : 0f;
        public static float Repeat(float t, float length) => Clamp(t - Floor(t / length) * length, 0f, length);
        public static float PingPong(float t, float length) { t = Repeat(t, length * 2f); return length - Abs(t - length); }
        public static float DeltaAngle(float current, float target) { var d = Repeat(target - current, 360f); if (d > 180f) d -= 360f; return d; }
        public static float LerpAngle(float a, float b, float t) { var d = Repeat(b - a, 360f); if (d > 180f) d -= 360f; return a + d * Clamp01(t); }
        public static float MoveTowards(float current, float target, float maxDelta) => Abs(target - current) <= maxDelta ? target : current + Sign(target - current) * maxDelta;
        public static float MoveTowardsAngle(float current, float target, float maxDelta)
        {
            var d = DeltaAngle(current, target);
            if (-maxDelta < d && d < maxDelta) return target;
            return MoveTowards(current, current + d, maxDelta);
        }
        public static float SmoothStep(float from, float to, float t) { t = Clamp01(t); t = -2f * t * t * t + 3f * t * t; return to * t + from * (1f - t); }
        public static bool Approximately(float a, float b) => Abs(b - a) < Max(1e-6f * Max(Abs(a), Abs(b)), Epsilon * 8f);
        public static float SmoothDamp(float current, float target, ref float velocity, float smoothTime, float maxSpeed, float deltaTime)
        {
            smoothTime = Max(0.0001f, smoothTime);
            var omega = 2f / smoothTime;
            var x = omega * deltaTime;
            var exp = 1f / (1f + x + 0.48f * x * x + 0.235f * x * x * x);
            var change = current - target;
            var original = target;
            var maxChange = maxSpeed * smoothTime;
            change = Clamp(change, -maxChange, maxChange);
            target = current - change;
            var temp = (velocity + omega * change) * deltaTime;
            velocity = (velocity - omega * temp) * exp;
            var output = target + (change + temp) * exp;
            if (original - current > 0f == output > original) { output = original; velocity = (output - original) / deltaTime; }
            return output;
        }
        public static float SmoothDamp(float current, float target, ref float velocity, float smoothTime) => SmoothDamp(current, target, ref velocity, smoothTime, Infinity, Clock.Dt);
    }
}
