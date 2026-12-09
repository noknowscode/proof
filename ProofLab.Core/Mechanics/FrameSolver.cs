using System.Numerics;

namespace ProofLab.Core.Mechanics;

/// <summary>A beam cross-section in N, mm, MPa. Iy bends fibres along local z (extreme distance Cz); Iz bends fibres along local y.</summary>
public readonly record struct Section(double A, double Iy, double Iz, double J, double Cy, double Cz, double E = 205_000, double G = 79_000)
{
    public static Section Round(double diameter)
    {
        var r = diameter / 2;
        var i = Math.PI * r * r * r * r / 4;
        return new Section(Math.PI * r * r, i, i, 2 * i, r, r);
    }

    /// <summary>A solid rectangle: <paramref name="alongY"/> wide on local y, <paramref name="alongZ"/> tall on local z.</summary>
    public static Section Rectangle(double alongY, double alongZ)
    {
        double a = Math.Max(alongY, alongZ), b = Math.Min(alongY, alongZ);
        var torsion = a * b * b * b * (1.0 / 3 - 0.21 * b / a * (1 - b * b * b * b / (12 * a * a * a * a)));
        return new Section(alongY * alongZ, alongY * Math.Pow(alongZ, 3) / 12, alongZ * Math.Pow(alongY, 3) / 12, torsion, alongY / 2, alongZ / 2);
    }
}

public readonly record struct FrameElement(int I, int J, Section Section);

/// <summary>Internal resultants of one element: constant axial force and torque, bending moments at both ends (local axes).</summary>
public readonly record struct ElementForces(double N, double Torque, double MyI, double MzI, double MyJ, double MzJ)
{
    /// <summary>Axial stress and von Mises stress at <paramref name="t"/> along the element, at fibre (y, z) in local axes.</summary>
    public (double Sigma, double VonMises) StressAt(in Section s, double t, double y, double z)
    {
        var my = MyI + (MyJ - MyI) * t;
        var mz = MzI + (MzJ - MzI) * t;
        var sigma = N / s.A + my * z / s.Iy - mz * y / s.Iz;
        var tau = s.J > 0 ? Torque * Math.Sqrt(y * y + z * z) / s.J : 0;
        return (sigma, Math.Sqrt(sigma * sigma + 3 * tau * tau));
    }
}

public sealed record FrameResult(double[] Displacements, ElementForces[] Forces)
{
    public Vector3 Translation(int node) => new((float)Displacements[node * 6], (float)Displacements[node * 6 + 1], (float)Displacements[node * 6 + 2]);
    public Vector3 Rotation(int node) => new((float)Displacements[node * 6 + 3], (float)Displacements[node * 6 + 4], (float)Displacements[node * 6 + 5]);
}

/// <summary>
/// A linear 3D frame (Euler-Bernoulli beams, six degrees of freedom per node) solved by the direct stiffness method.
/// The stiffness matrix is assembled and Cholesky-factored once; each load case is then two triangular solves.
/// Units: N, mm, MPa.
/// </summary>
public sealed class FrameSolver
{
    private readonly Vector3[] _nodes;
    private readonly FrameElement[] _elements;
    private readonly int[] _free;        // global dof → index in the reduced system, or −1 when fixed
    private readonly double[] _factor;   // lower Cholesky factor of the reduced stiffness, row-major
    private readonly int _n;
    private readonly double[][] _local;  // 12×12 local stiffness per element, row-major
    private readonly Vector3[][] _axes;  // local x, y, z per element

    public FrameSolver(IReadOnlyList<Vector3> nodes, IReadOnlyList<FrameElement> elements, IEnumerable<int> fixedNodes)
    {
        _nodes = [.. nodes];
        _elements = [.. elements];
        var dof = _nodes.Length * 6;
        _free = new int[dof];
        var isFixed = new bool[dof];
        foreach (var node in fixedNodes)
            for (var d = 0; d < 6; d++) isFixed[node * 6 + d] = true;
        for (var d = 0; d < dof; d++) _free[d] = isFixed[d] ? -1 : _n++;

        _local = new double[_elements.Length][];
        _axes = new Vector3[_elements.Length][];
        var k = new double[_n * _n];
        Span<int> map = stackalloc int[12];
        var global = new double[144];
        for (var e = 0; e < _elements.Length; e++)
        {
            var el = _elements[e];
            _axes[e] = LocalAxes(_nodes[el.I], _nodes[el.J]);
            _local[e] = LocalStiffness(el.Section, Vector3.Distance(_nodes[el.I], _nodes[el.J]));
            ToGlobal(_local[e], _axes[e], global);
            for (var d = 0; d < 6; d++) { map[d] = _free[el.I * 6 + d]; map[6 + d] = _free[el.J * 6 + d]; }
            for (var r = 0; r < 12; r++)
            {
                if (map[r] < 0) continue;
                for (var c = 0; c < 12; c++)
                    if (map[c] >= 0) k[map[r] * _n + map[c]] += global[r * 12 + c];
            }
        }
        _factor = Cholesky(k, _n);
    }

    public int DegreesOfFreedom => _n;
    public IReadOnlyList<Vector3> Nodes => _nodes;
    public IReadOnlyList<FrameElement> Elements => _elements;

    /// <summary>Local x (along the element), y and z of an element. Local z stays as close to global Z as it can.</summary>
    public Vector3[] Axes(int element) => _axes[element];

    /// <summary>Solves for nodal loads given as (node, force, moment).</summary>
    public FrameResult Solve(IEnumerable<(int Node, Vector3 Force, Vector3 Moment)> loads)
    {
        var f = new double[_n];
        foreach (var (node, force, moment) in loads)
        {
            Span<float> v = [force.X, force.Y, force.Z, moment.X, moment.Y, moment.Z];
            for (var d = 0; d < 6; d++)
                if (_free[node * 6 + d] is >= 0 and var i) f[i] += v[d];
        }
        // L y = f, then Lᵀ x = y.
        for (var i = 0; i < _n; i++)
        {
            var sum = f[i];
            for (var j = 0; j < i; j++) sum -= _factor[i * _n + j] * f[j];
            f[i] = sum / _factor[i * _n + i];
        }
        for (var i = _n - 1; i >= 0; i--)
        {
            var sum = f[i];
            for (var j = i + 1; j < _n; j++) sum -= _factor[j * _n + i] * f[j];
            f[i] = sum / _factor[i * _n + i];
        }

        var u = new double[_nodes.Length * 6];
        for (var d = 0; d < u.Length; d++)
            if (_free[d] >= 0) u[d] = f[_free[d]];

        var forces = new ElementForces[_elements.Length];
        Span<double> local = stackalloc double[12];
        Span<double> end = stackalloc double[12];
        for (var e = 0; e < _elements.Length; e++)
        {
            var el = _elements[e];
            var axes = _axes[e];
            for (var block = 0; block < 4; block++)
            {
                var o = (block < 2 ? el.I : el.J) * 6 + (block % 2) * 3;
                for (var a = 0; a < 3; a++)
                    local[block * 3 + a] = axes[a].X * u[o] + axes[a].Y * u[o + 1] + axes[a].Z * u[o + 2];
            }
            for (var r = 0; r < 12; r++)
            {
                double sum = 0;
                for (var c = 0; c < 12; c++) sum += _local[e][r * 12 + c] * local[c];
                end[r] = sum;
            }
            forces[e] = new ElementForces(end[6], end[9], -end[4], -end[5], end[10], end[11]);
        }
        return new FrameResult(u, forces);
    }

    private static Vector3[] LocalAxes(Vector3 a, Vector3 b)
    {
        var x = Vector3.Normalize(b - a);
        var up = MathF.Abs(Vector3.Dot(x, Vector3.UnitZ)) > 0.95f ? Vector3.UnitX : Vector3.UnitZ;
        var y = Vector3.Normalize(Vector3.Cross(up, x));
        return [x, y, Vector3.Cross(x, y)];
    }

    private static double[] LocalStiffness(in Section s, double length)
    {
        var k = new double[144];
        void Set(int r, int c, double v) { k[r * 12 + c] = v; k[c * 12 + r] = v; }
        double l = length, l2 = l * l, l3 = l2 * l;
        var axial = s.E * s.A / l;
        Set(0, 0, axial); Set(0, 6, -axial); Set(6, 6, axial);
        var torsion = s.G * s.J / l;
        Set(3, 3, torsion); Set(3, 9, -torsion); Set(9, 9, torsion);
        // Bending about local z: v and θz.
        double a = 12 * s.E * s.Iz / l3, b = 6 * s.E * s.Iz / l2, c = 4 * s.E * s.Iz / l, d = 2 * s.E * s.Iz / l;
        Set(1, 1, a); Set(1, 5, b); Set(1, 7, -a); Set(1, 11, b);
        Set(5, 5, c); Set(5, 7, -b); Set(5, 11, d);
        Set(7, 7, a); Set(7, 11, -b); Set(11, 11, c);
        // Bending about local y: w and θy.
        a = 12 * s.E * s.Iy / l3; b = 6 * s.E * s.Iy / l2; c = 4 * s.E * s.Iy / l; d = 2 * s.E * s.Iy / l;
        Set(2, 2, a); Set(2, 4, -b); Set(2, 8, -a); Set(2, 10, -b);
        Set(4, 4, c); Set(4, 8, b); Set(4, 10, d);
        Set(8, 8, a); Set(8, 10, b); Set(10, 10, c);
        return k;
    }

    /// <summary>global = Tᵀ · local · T, with T made of four copies of the 3×3 rotation whose rows are the local axes.</summary>
    private static void ToGlobal(double[] local, Vector3[] axes, double[] global)
    {
        Span<double> r = [axes[0].X, axes[0].Y, axes[0].Z, axes[1].X, axes[1].Y, axes[1].Z, axes[2].X, axes[2].Y, axes[2].Z];
        Span<double> temp = stackalloc double[144]; // local · T
        for (var row = 0; row < 12; row++)
            for (var block = 0; block < 4; block++)
                for (var c = 0; c < 3; c++)
                {
                    double sum = 0;
                    for (var m = 0; m < 3; m++) sum += local[row * 12 + block * 3 + m] * r[m * 3 + c];
                    temp[row * 12 + block * 3 + c] = sum;
                }
        for (var block = 0; block < 4; block++)
            for (var rr = 0; rr < 3; rr++)
                for (var col = 0; col < 12; col++)
                {
                    double sum = 0;
                    for (var m = 0; m < 3; m++) sum += r[m * 3 + rr] * temp[(block * 3 + m) * 12 + col];
                    global[(block * 3 + rr) * 12 + col] = sum;
                }
    }

    private static double[] Cholesky(double[] a, int n)
    {
        for (var j = 0; j < n; j++)
        {
            var diagonal = a[j * n + j];
            for (var k = 0; k < j; k++) diagonal -= a[j * n + k] * a[j * n + k];
            if (diagonal <= 0) throw new InvalidOperationException("The frame is a mechanism: add supports.");
            diagonal = Math.Sqrt(diagonal);
            a[j * n + j] = diagonal;
            for (var i = j + 1; i < n; i++)
            {
                var sum = a[i * n + j];
                for (var k = 0; k < j; k++) sum -= a[i * n + k] * a[j * n + k];
                a[i * n + j] = sum / diagonal;
            }
        }
        return a;
    }
}
