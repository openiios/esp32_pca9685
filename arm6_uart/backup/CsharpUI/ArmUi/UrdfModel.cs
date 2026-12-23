using System.Globalization;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Xml.Linq;

namespace ArmUi;

public enum UrdfGeometryKind
{
    Box,
    Cylinder,
    Sphere
}

/// <summary>URDF 中一个 link 的一个 visual 描述</summary>
public sealed class UrdfVisual
{
    public double[] Xyz { get; set; } = { 0, 0, 0 };
    public double[] Rpy { get; set; } = { 0, 0, 0 };
    public UrdfGeometryKind Kind { get; set; } = UrdfGeometryKind.Box;
    public double[] Size { get; set; } = { 0.01, 0.01, 0.01 };   // Box: x y z
    public double Radius { get; set; } = 0.01;                  // Cylinder / Sphere
    public double Length { get; set; } = 0.01;                  // Cylinder
    public Color Color { get; set; } = Color.FromRgb(160, 160, 160);
}

/// <summary>URDF joint 描述</summary>
public sealed class UrdfJoint
{
    public string Name { get; set; } = "";
    public string Type { get; set; } = "fixed";
    public string Parent { get; set; } = "";
    public string Child { get; set; } = "";
    public double[] Xyz { get; set; } = { 0, 0, 0 };
    public double[] Rpy { get; set; } = { 0, 0, 0 };
    public double[] Axis { get; set; } = { 0, 0, 1 };
    public double Lower { get; set; } = 0;
    public double Upper { get; set; } = 0;

    public string? MimicJoint { get; set; }
    public double MimicMultiplier { get; set; } = 1;
    public double MimicOffset { get; set; } = 0;

    public bool IsRevolute => Type == "revolute" || Type == "continuous";
}

/// <summary>URDF 解析结果</summary>
public sealed class UrdfModel
{
    public string Name { get; private set; } = "";
    public Dictionary<string, Color> Materials { get; } = new();
    public Dictionary<string, List<UrdfVisual>> Links { get; } = new();
    public List<UrdfJoint> Joints { get; } = new();
    public Dictionary<string, List<UrdfJoint>> JointsByParent { get; } = new();
    public string RootLink { get; private set; } = "";

    public static UrdfModel Load(string path)
    {
        return Parse(XDocument.Load(path));
    }

    public static UrdfModel Parse(XDocument doc)
    {
        var model = new UrdfModel();
        XElement root = doc.Root ?? throw new InvalidDataException("URDF 为空");
        model.Name = (string?)root.Attribute("name") ?? "";

        // 1. 顶层材质
        foreach (XElement mat in root.Elements("material"))
        {
            string? name = (string?)mat.Attribute("name");
            XElement? color = mat.Element("color");
            if (name != null && color != null)
                model.Materials[name] = ParseColor((string?)color.Attribute("rgba"));
        }

        // 2. link 与 visual
        foreach (XElement link in root.Elements("link"))
        {
            string name = (string?)link.Attribute("name") ?? "";
            var visuals = new List<UrdfVisual>();

            foreach (XElement visual in link.Elements("visual"))
            {
                var v = new UrdfVisual();

                XElement? origin = visual.Element("origin");
                v.Xyz = ParseDoubles((string?)origin?.Attribute("xyz"), 3);
                v.Rpy = ParseDoubles((string?)origin?.Attribute("rpy"), 3);

                XElement? geometry = visual.Element("geometry");
                XElement? box = geometry?.Element("box");
                XElement? cylinder = geometry?.Element("cylinder");
                XElement? sphere = geometry?.Element("sphere");

                if (box != null)
                {
                    v.Kind = UrdfGeometryKind.Box;
                    v.Size = ParseDoubles((string?)box.Attribute("size"), 3, 0.01);
                }
                else if (cylinder != null)
                {
                    v.Kind = UrdfGeometryKind.Cylinder;
                    v.Radius = ParseDouble((string?)cylinder.Attribute("radius"), 0.01);
                    v.Length = ParseDouble((string?)cylinder.Attribute("length"), 0.01);
                }
                else if (sphere != null)
                {
                    v.Kind = UrdfGeometryKind.Sphere;
                    v.Radius = ParseDouble((string?)sphere.Attribute("radius"), 0.01);
                }

                XElement? material = visual.Element("material");
                if (material != null)
                {
                    string? matName = (string?)material.Attribute("name");
                    XElement? colorEl = material.Element("color");
                    if (colorEl != null)
                        v.Color = ParseColor((string?)colorEl.Attribute("rgba"));
                    else if (matName != null && model.Materials.TryGetValue(matName, out Color c))
                        v.Color = c;
                }

                visuals.Add(v);
            }

            model.Links[name] = visuals;
        }

        // 3. joint
        foreach (XElement joint in root.Elements("joint"))
        {
            var j = new UrdfJoint();
            j.Name = (string?)joint.Attribute("name") ?? "";
            j.Type = (string?)joint.Attribute("type") ?? "fixed";
            j.Parent = (string?)joint.Element("parent")?.Attribute("link") ?? "";
            j.Child = (string?)joint.Element("child")?.Attribute("link") ?? "";

            XElement? origin = joint.Element("origin");
            j.Xyz = ParseDoubles((string?)origin?.Attribute("xyz"), 3);
            j.Rpy = ParseDoubles((string?)origin?.Attribute("rpy"), 3);

            XElement? axis = joint.Element("axis");
            if (axis != null)
                j.Axis = ParseDoubles((string?)axis.Attribute("xyz"), 3, 1);

            XElement? limit = joint.Element("limit");
            if (limit != null)
            {
                j.Lower = ParseDouble((string?)limit.Attribute("lower"), 0);
                j.Upper = ParseDouble((string?)limit.Attribute("upper"), 0);
            }

            XElement? mimic = joint.Element("mimic");
            if (mimic != null)
            {
                j.MimicJoint = (string?)mimic.Attribute("joint");
                j.MimicMultiplier = ParseDouble((string?)mimic.Attribute("multiplier"), 1);
                j.MimicOffset = ParseDouble((string?)mimic.Attribute("offset"), 0);
            }

            model.Joints.Add(j);
            if (!model.JointsByParent.TryGetValue(j.Parent, out var list))
            {
                list = new List<UrdfJoint>();
                model.JointsByParent[j.Parent] = list;
            }
            list.Add(j);
        }

        // 4. 找根 link：不是任何 joint 的 child
        var childLinks = new HashSet<string>(model.Joints.Select(j => j.Child));
        model.RootLink = model.Links.Keys.FirstOrDefault(k => !childLinks.Contains(k))
                         ?? model.Links.Keys.FirstOrDefault()
                         ?? "";

        return model;
    }

    private static double[] ParseDoubles(string? text, int count, double fallback = 0)
    {
        var result = new double[count];
        for (int i = 0; i < count; i++) result[i] = fallback;
        if (string.IsNullOrWhiteSpace(text)) return result;

        string[] parts = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < count && i < parts.Length; i++)
        {
            if (double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out double d))
                result[i] = d;
        }
        return result;
    }

    private static double ParseDouble(string? text, double fallback)
    {
        if (string.IsNullOrWhiteSpace(text)) return fallback;
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double d)
            ? d
            : fallback;
    }

    private static Color ParseColor(string? text)
    {
        double[] rgba = ParseDoubles(text, 4, 0);
        if (rgba[3] == 0) rgba[3] = 1;
        byte r = (byte)Math.Clamp(rgba[0] * 255.0, 0, 255);
        byte g = (byte)Math.Clamp(rgba[1] * 255.0, 0, 255);
        byte b = (byte)Math.Clamp(rgba[2] * 255.0, 0, 255);
        byte a = (byte)Math.Clamp(rgba[3] * 255.0, 0, 255);
        return Color.FromArgb(a, r, g, b);
    }
}

/// <summary>
/// 4x4 齐次变换矩阵（列向量约定），用于 URDF 正向运动学计算。
/// </summary>
public readonly struct Mat4
{
    public readonly double M00, M01, M02, M03;
    public readonly double M10, M11, M12, M13;
    public readonly double M20, M21, M22, M23;
    public readonly double M30, M31, M32, M33;

    public Mat4(double m00, double m01, double m02, double m03,
                double m10, double m11, double m12, double m13,
                double m20, double m21, double m22, double m23,
                double m30, double m31, double m32, double m33)
    {
        M00 = m00; M01 = m01; M02 = m02; M03 = m03;
        M10 = m10; M11 = m11; M12 = m12; M13 = m13;
        M20 = m20; M21 = m21; M22 = m22; M23 = m23;
        M30 = m30; M31 = m31; M32 = m32; M33 = m33;
    }

    public static Mat4 Identity => new(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1);

    public static Mat4 Translation(double x, double y, double z) =>
        new(1, 0, 0, x, 0, 1, 0, y, 0, 0, 1, z, 0, 0, 0, 1);

    public static Mat4 Translation(double[] xyz) => Translation(xyz[0], xyz[1], xyz[2]);

    public static Mat4 RotX(double a)
    {
        double c = Math.Cos(a), s = Math.Sin(a);
        return new Mat4(1, 0, 0, 0, 0, c, -s, 0, 0, s, c, 0, 0, 0, 0, 1);
    }

    public static Mat4 RotY(double a)
    {
        double c = Math.Cos(a), s = Math.Sin(a);
        return new Mat4(c, 0, s, 0, 0, 1, 0, 0, -s, 0, c, 0, 0, 0, 0, 1);
    }

    public static Mat4 RotZ(double a)
    {
        double c = Math.Cos(a), s = Math.Sin(a);
        return new Mat4(c, -s, 0, 0, s, c, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1);
    }

    /// <summary>URDF rpy：固定轴 X-Y-Z，等价于 Rz(yaw) * Ry(pitch) * Rx(roll)</summary>
    public static Mat4 Rpy(double roll, double pitch, double yaw) =>
        RotZ(yaw) * RotY(pitch) * RotX(roll);

    public static Mat4 Rpy(double[] rpy) => Rpy(rpy[0], rpy[1], rpy[2]);

    public static Mat4 AxisAngle(double[] axis, double angle)
    {
        double x = axis[0], y = axis[1], z = axis[2];
        double len = Math.Sqrt(x * x + y * y + z * z);
        if (len < 1e-12 || Math.Abs(angle) < 1e-12) return Identity;
        x /= len; y /= len; z /= len;

        double c = Math.Cos(angle), s = Math.Sin(angle), t = 1 - c;
        return new Mat4(
            t * x * x + c,     t * x * y - s * z, t * x * z + s * y, 0,
            t * x * y + s * z, t * y * y + c,     t * y * z - s * x, 0,
            t * x * z - s * y, t * y * z + s * x, t * z * z + c,     0,
            0,                 0,                 0,                 1);
    }

    public static Mat4 operator *(Mat4 a, Mat4 b)
    {
        return new Mat4(
            a.M00 * b.M00 + a.M01 * b.M10 + a.M02 * b.M20 + a.M03 * b.M30,
            a.M00 * b.M01 + a.M01 * b.M11 + a.M02 * b.M21 + a.M03 * b.M31,
            a.M00 * b.M02 + a.M01 * b.M12 + a.M02 * b.M22 + a.M03 * b.M32,
            a.M00 * b.M03 + a.M01 * b.M13 + a.M02 * b.M23 + a.M03 * b.M33,

            a.M10 * b.M00 + a.M11 * b.M10 + a.M12 * b.M20 + a.M13 * b.M30,
            a.M10 * b.M01 + a.M11 * b.M11 + a.M12 * b.M21 + a.M13 * b.M31,
            a.M10 * b.M02 + a.M11 * b.M12 + a.M12 * b.M22 + a.M13 * b.M32,
            a.M10 * b.M03 + a.M11 * b.M13 + a.M12 * b.M23 + a.M13 * b.M33,

            a.M20 * b.M00 + a.M21 * b.M10 + a.M22 * b.M20 + a.M23 * b.M30,
            a.M20 * b.M01 + a.M21 * b.M11 + a.M22 * b.M21 + a.M23 * b.M31,
            a.M20 * b.M02 + a.M21 * b.M12 + a.M22 * b.M22 + a.M23 * b.M32,
            a.M20 * b.M03 + a.M21 * b.M13 + a.M22 * b.M23 + a.M23 * b.M33,

            a.M30 * b.M00 + a.M31 * b.M10 + a.M32 * b.M20 + a.M33 * b.M30,
            a.M30 * b.M01 + a.M31 * b.M11 + a.M32 * b.M21 + a.M33 * b.M31,
            a.M30 * b.M02 + a.M31 * b.M12 + a.M32 * b.M22 + a.M33 * b.M32,
            a.M30 * b.M03 + a.M31 * b.M13 + a.M32 * b.M23 + a.M33 * b.M33);
    }

    /// <summary>转换为 WPF Matrix3D（WPF 使用行向量约定，需转置）</summary>
    public Matrix3D ToMatrix3D()
    {
        return new Matrix3D(
            M00, M10, M20, 0,
            M01, M11, M21, 0,
            M02, M12, M22, 0,
            M03, M13, M23, 1);
    }
}
