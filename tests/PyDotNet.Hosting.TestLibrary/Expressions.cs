using PyDotNet.Exports;

[assembly: PyExport("PyDotNet.Hosting.TestLibrary.Geometry.*")]

namespace PyDotNet.Hosting.TestLibrary
{
    // A recursive structure exported by its root alone (#266): IncludeDerived brings in
    // Number, Sum and Product without an attribute on each.

    /// <summary>An arithmetic expression.</summary>
    [PyExport(IncludeDerived = true)]
    public abstract class Expression
    {
        public abstract double Evaluate();

        public abstract Expression[] Children();

        public static Expression Parse(string text)
        {
            var sum = text.Split('+');
            if (sum.Length > 1)
            {
                return new Sum(Parse(sum[0]), Parse(string.Join("+", sum[1..])));
            }

            var product = text.Split('*');
            return product.Length > 1
                ? new Product(Parse(product[0]), Parse(string.Join("*", product[1..])))
                : new Number(double.Parse(text, System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    public sealed class Number(double value) : Expression
    {
        public double Value => value;
        public override double Evaluate() => value;
        public override Expression[] Children() => [];
    }

    public sealed class Sum(Expression left, Expression right) : Expression
    {
        public override double Evaluate() => left.Evaluate() + right.Evaluate();
        public override Expression[] Children() => [left, right];
    }

    public sealed class Product(Expression left, Expression right) : Expression
    {
        public override double Evaluate() => left.Evaluate() * right.Evaluate();
        public override Expression[] Children() => [left, right];
    }
}

namespace PyDotNet.Hosting.TestLibrary.Geometry
{
    // Exported by the namespace pattern above, without attributes.

    public sealed class Point(double x, double y)
    {
        public double X => x;
        public double Y => y;
    }

    public static class Distance
    {
        public static double Manhattan(Point a, Point b) => Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y);
    }
}
