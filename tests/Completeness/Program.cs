using System;

namespace CompletenessAudit;

public readonly record struct Number(int Value)
{
    public static Number operator +(Number a, Number b)
        => new(a.Value + b.Value);

    public static implicit operator Number(int value)
        => new(value);

    public static explicit operator int(Number value)
        => value.Value;
}

public class Sample<T>
{
    public event Action? Changed;

    public T? Item { get; set; }

    public int Execute(int input)
    {
        int Local(int value) => value + 1;

        Number first = input;
        Number second = new(2);
        Number result = first + second;
        int converted = (int)result;

        Action handler = () => Console.WriteLine(input);

        Changed += handler;
        Changed?.Invoke();
        Changed -= handler;

        int[] values = [1, 2, 3];
        values[0] = input;
        values[1]++;

        object candidate = input;

        if (candidate is int matched)
            converted += matched;

        var sample = new Sample<int> { Item = 5 };

        return Local(converted) + sample.Item;
    }
}

public static class Program
{
    public static void Main()
    {
        Console.WriteLine(new Sample<int>().Execute(3));
    }
}

public static class Edges
{
    public static Number Chain(Number a, Number b, Number c) => a + b + c;

    public static void Compound(Number total)
    {
        total += 5;
    }

    public static int BuiltIn(int a, int b) => a + b;

    public static void Arrays(int[] grid, int[][] jagged)
    {
        grid[0] += 1;
        jagged[0][1] = 2;
        System.Threading.Interlocked.Increment(ref grid[1]);
        (grid[0], grid[1]) = (grid[1], grid[0]);
        grid = [];
    }

    public static Number Field = 7;
}

public static class AnonymousCases
{
    public static void Outer()
    {
        Action first = () => Sink(101);
        Action second = delegate { Sink(102); };
        Action nested = () => { Action inner = () => Sink(103); inner(); };
        Action pairA = () => Sink(104), pairB = () => Sink(105);
        first(); second(); nested(); pairA(); pairB();
    }

    private static void Sink(int marker) => Console.WriteLine(marker);
}

public static class IdentityCases
{
    public static Action Automatic { get; } = () => Console.WriteLine(201);
    public static Action Computed => () => Console.WriteLine(202);

    public static void FirstOwner<TItem>(TItem item)
    {
        void Same() => Console.WriteLine(203);
        Same();
    }

    public static void SecondOwner<TItem>(TItem item)
    {
        void Same() => Console.WriteLine(204);
        Same();
    }
}
