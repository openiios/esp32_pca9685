using System.Windows.Media.Media3D;

namespace ArmUi;

/// <summary>把 URDF 的 box / cylinder / sphere 生成 WPF 3D 网格（几何中心在原点）。</summary>
public static class UrdfMeshBuilder
{
    public static MeshGeometry3D Build(UrdfVisual visual)
    {
        return visual.Kind switch
        {
            UrdfGeometryKind.Box => BuildBox(visual.Size[0], visual.Size[1], visual.Size[2]),
            UrdfGeometryKind.Cylinder => BuildCylinder(visual.Radius, visual.Length),
            _ => BuildSphere(visual.Radius)
        };
    }

    private static void AddQuad(MeshGeometry3D mesh, Point3D a, Point3D b, Point3D c, Point3D d, Vector3D n)
    {
        int i = mesh.Positions.Count;
        mesh.Positions.Add(a);
        mesh.Positions.Add(b);
        mesh.Positions.Add(c);
        mesh.Positions.Add(d);
        mesh.Normals.Add(n);
        mesh.Normals.Add(n);
        mesh.Normals.Add(n);
        mesh.Normals.Add(n);
        mesh.TriangleIndices.Add(i);
        mesh.TriangleIndices.Add(i + 1);
        mesh.TriangleIndices.Add(i + 2);
        mesh.TriangleIndices.Add(i);
        mesh.TriangleIndices.Add(i + 2);
        mesh.TriangleIndices.Add(i + 3);
    }

    private static void AddTriangle(MeshGeometry3D mesh, Point3D a, Point3D b, Point3D c, Vector3D n)
    {
        int i = mesh.Positions.Count;
        mesh.Positions.Add(a);
        mesh.Positions.Add(b);
        mesh.Positions.Add(c);
        mesh.Normals.Add(n);
        mesh.Normals.Add(n);
        mesh.Normals.Add(n);
        mesh.TriangleIndices.Add(i);
        mesh.TriangleIndices.Add(i + 1);
        mesh.TriangleIndices.Add(i + 2);
    }

    private static MeshGeometry3D BuildBox(double sx, double sy, double sz)
    {
        var mesh = new MeshGeometry3D();
        double x = sx / 2, y = sy / 2, z = sz / 2;

        // +X / -X
        AddQuad(mesh,
            new Point3D(x, -y, -z), new Point3D(x, y, -z), new Point3D(x, y, z), new Point3D(x, -y, z),
            new Vector3D(1, 0, 0));
        AddQuad(mesh,
            new Point3D(-x, -y, z), new Point3D(-x, y, z), new Point3D(-x, y, -z), new Point3D(-x, -y, -z),
            new Vector3D(-1, 0, 0));

        // +Y / -Y
        AddQuad(mesh,
            new Point3D(-x, y, -z), new Point3D(-x, y, z), new Point3D(x, y, z), new Point3D(x, y, -z),
            new Vector3D(0, 1, 0));
        AddQuad(mesh,
            new Point3D(-x, -y, z), new Point3D(-x, -y, -z), new Point3D(x, -y, -z), new Point3D(x, -y, z),
            new Vector3D(0, -1, 0));

        // +Z / -Z
        AddQuad(mesh,
            new Point3D(-x, -y, z), new Point3D(x, -y, z), new Point3D(x, y, z), new Point3D(-x, y, z),
            new Vector3D(0, 0, 1));
        AddQuad(mesh,
            new Point3D(-x, y, -z), new Point3D(x, y, -z), new Point3D(x, -y, -z), new Point3D(-x, -y, -z),
            new Vector3D(0, 0, -1));

        return mesh;
    }

    private static MeshGeometry3D BuildCylinder(double radius, double length)
    {
        var mesh = new MeshGeometry3D();
        const int segments = 24;
        double half = length / 2;

        for (int i = 0; i < segments; i++)
        {
            double a0 = 2 * Math.PI * i / segments;
            double a1 = 2 * Math.PI * (i + 1) / segments;

            double c0 = Math.Cos(a0), s0 = Math.Sin(a0);
            double c1 = Math.Cos(a1), s1 = Math.Sin(a1);

            var p0 = new Point3D(radius * c0, radius * s0, -half);
            var p1 = new Point3D(radius * c1, radius * s1, -half);
            var p2 = new Point3D(radius * c1, radius * s1, half);
            var p3 = new Point3D(radius * c0, radius * s0, half);

            // 侧面：每个顶点用自己的径向法线
            int idx = mesh.Positions.Count;
            mesh.Positions.Add(p0); mesh.Positions.Add(p1);
            mesh.Positions.Add(p2); mesh.Positions.Add(p3);

            mesh.Normals.Add(new Vector3D(c0, s0, 0));
            mesh.Normals.Add(new Vector3D(c1, s1, 0));
            mesh.Normals.Add(new Vector3D(c1, s1, 0));
            mesh.Normals.Add(new Vector3D(c0, s0, 0));

            mesh.TriangleIndices.Add(idx); mesh.TriangleIndices.Add(idx + 1); mesh.TriangleIndices.Add(idx + 2);
            mesh.TriangleIndices.Add(idx); mesh.TriangleIndices.Add(idx + 2); mesh.TriangleIndices.Add(idx + 3);

            // 上下端盖
            var topCenter = new Point3D(0, 0, half);
            var bottomCenter = new Point3D(0, 0, -half);
            AddTriangle(mesh, topCenter, p3, p2, new Vector3D(0, 0, 1));
            AddTriangle(mesh, bottomCenter, p1, p0, new Vector3D(0, 0, -1));
        }

        return mesh;
    }

    private static MeshGeometry3D BuildSphere(double radius)
    {
        var mesh = new MeshGeometry3D();
        const int latCount = 10;
        const int lonCount = 20;

        Point3D P(int lat, int lon)
        {
            double phi = Math.PI * lat / latCount;       // 0..π，从 +Z 到 -Z
            double theta = 2 * Math.PI * lon / lonCount; // 0..2π
            double r = Math.Sin(phi);
            return new Point3D(radius * r * Math.Cos(theta),
                               radius * r * Math.Sin(theta),
                               radius * Math.Cos(phi));
        }

        Vector3D N(Point3D p) => new(p.X / radius, p.Y / radius, p.Z / radius);

        void AddVertex(Point3D p)
        {
            mesh.Positions.Add(p);
            mesh.Normals.Add(N(p));
        }

        for (int lat = 0; lat < latCount; lat++)
        {
            for (int lon = 0; lon < lonCount; lon++)
            {
                Point3D a = P(lat, lon);
                Point3D b = P(lat + 1, lon);
                Point3D c = P(lat + 1, lon + 1);
                Point3D d = P(lat, lon + 1);

                if (lat != 0)
                {
                    int i = mesh.Positions.Count;
                    AddVertex(a); AddVertex(b); AddVertex(c);
                    mesh.TriangleIndices.Add(i); mesh.TriangleIndices.Add(i + 1); mesh.TriangleIndices.Add(i + 2);
                }
                if (lat != latCount - 1)
                {
                    int i = mesh.Positions.Count;
                    AddVertex(a); AddVertex(c); AddVertex(d);
                    mesh.TriangleIndices.Add(i); mesh.TriangleIndices.Add(i + 1); mesh.TriangleIndices.Add(i + 2);
                }
            }
        }

        return mesh;
    }
}
