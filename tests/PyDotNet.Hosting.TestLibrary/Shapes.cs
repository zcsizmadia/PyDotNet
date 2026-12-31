using PyDotNet.Exports;

namespace PyDotNet.Hosting.TestLibrary;

// A small class hierarchy (#266): an abstract exported root, a base that is not exported,
// and exported classes beneath them. Python sees Shape as the base of Circle and Square,
// and Circle also gets what NamedShape adds.

/// <summary>A shape with an area.</summary>
[PyExport]
public abstract class Shape
{
    /// <summary>The shape's area.</summary>
    public abstract double Area();

    /// <summary>What kind of shape this is.</summary>
    public virtual string Kind => "shape";

    /// <summary>Twice the area, through a virtual call.</summary>
    public double DoubleArea() => 2 * Area();
}

/// <summary>A shape with a name. Not exported: Circle carries its members.</summary>
public abstract class NamedShape(string name) : Shape
{
    public string Name { get; } = name;

    public string Describe() => $"{Name} ({Kind})";
}

[PyExport]
public sealed class Circle(double radius) : NamedShape("circle")
{
    public double Radius { get; } = radius;

    public override double Area() => 3 * Radius * Radius;

    public override string Kind => "round";
}

[PyExport]
public class Square(double side) : Shape
{
    public double Side { get; } = side;

    public override double Area() => Side * Side;
}

/// <summary>Not exported: reaches Python as the nearest exported class, Square.</summary>
public sealed class ColouredSquare(double side, string colour) : Square(side)
{
    public string Colour { get; } = colour;

    public override string Kind => Colour + " square";
}

/// <summary>Hands out shapes typed only as their base.</summary>
[PyExport]
public static class Shapes
{
    public static Shape Make(string kind) => kind switch
    {
        "circle" => new Circle(1),
        "red" => new ColouredSquare(2, "red"),
        _ => new Square(2),
    };

    public static double TotalArea(Shape[] shapes) => shapes.Sum(s => s.Area());
}

/// <summary>
/// A constrained generic (#266): exported as ShapeBagOfShape, ShapeBagOfCircle and
/// ShapeBagOfSquare, one per exported type its constraint admits.
/// </summary>
[PyExport]
public sealed class ShapeBag<T> where T : Shape
{
    private readonly List<T> _items = [];

    public void Add(T item) => _items.Add(item);

    public T First() => _items[0];

    public int Count => _items.Count;

    public double TotalArea() => _items.Sum(s => s.Area());
}
