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

public interface IWorker
{
    int Rate { get; }
    int this[int index] { get; }
    event Action? Finished;
    void Work();
}

public sealed class ImplicitWorker : IWorker
{
    public int Rate => 1;
    public int this[int index] => index;
    public event Action? Finished;
    public void Work() => Finished?.Invoke();
}

public sealed class ExplicitWorker : IWorker
{
    int IWorker.Rate => 2;
    int IWorker.this[int index] => index;
    event Action? IWorker.Finished { add { } remove { } }
    void IWorker.Work() { }
}

public interface IStart { void Start(); }
public interface IBegin { void Start(); }
public class StartBase { public void Start() { } }
public sealed class Starter : StartBase, IStart, IBegin { }

public interface IHandler<TMessage> { void Handle(TMessage message); }
public sealed class TextHandler : IHandler<string> { public void Handle(string message) { } }
public sealed class IntHandler : IHandler<int> { public void Handle(int message) { } }
public sealed class AnyHandler<TMessage> : IHandler<TMessage> { public void Handle(TMessage message) { } }

public abstract class Shape
{
    public abstract void Draw();
    public virtual void Move() { }
    public virtual int Sides => 0;
}

public class Square : Shape
{
    public override void Draw() { }
    public override void Move() { }
    public override int Sides => 4;
}

public class Tile : Square
{
    public override void Move() => base.Move();
    public new void Draw() { }
}

public interface IGreeter { void Greet() { } }
public sealed class QuietGreeter : IGreeter { }
public sealed class LoudGreeter : IGreeter { public void Greet() { } }

public interface IHasTag { int Tag { get; } }
public sealed record Tagged(int Tag) : IHasTag;

public static class Dispatch
{
    public static void ThroughInterface(IWorker worker) => worker.Work();
    public static void ThroughInherited(IStart starter) => starter.Start();
    public static void ThroughClosed(IHandler<string> handler) => handler.Handle("x");
    public static void ThroughOpen<TAny>(IHandler<TAny> handler, TAny value) => handler.Handle(value);
    public static void ThroughAbstract(Shape shape) => shape.Draw();
    public static void ThroughVirtual(Shape shape) => shape.Move();
    public static void ThroughNarrow(Square square) => square.Move();
    public static void ThroughSealed(ImplicitWorker worker) => worker.Work();
    public static void ThroughDefault(IGreeter greeter) => greeter.Greet();
}

public static class OverloadCases
{
    public static void Run()
    {
        Print(1);
        Print("first");
        Print("second");
        Alone(1);
    }

    private static void Print(int value) { }
    private static void Print(string value) { }
    private static void Alone(int value) { }
}

public static class LongNames
{
    public interface IConversion { void TryConvertToScalarValue(); }

    public sealed class EnumerationConversionPolicy : IConversion
    {
        public void TryConvertToScalarValue() { }
    }

    public sealed class ByteArrayConversionPolicy : IConversion
    {
        public void TryConvertToScalarValue() { }
    }

    public static void Run(IConversion conversion) =>
        conversion.TryConvertToScalarValue();
}

public static class EntryLocals
{
    public static int Run(int[] items, (int, int)[] pairs)
    {
        int sum = 0;
        foreach (var iteration in items) // first scope
            sum += iteration;
        foreach (var iteration in items) // second scope
            sum -= iteration;
        foreach (var (leftEntry, rightEntry) in pairs)
            sum += leftEntry + rightEntry;
        try { throw new InvalidOperationException(); }
        catch (InvalidOperationException caughtEntry) when (caughtEntry.Message.Length > 0)
        {
            sum += caughtEntry.Message.Length;
        }
        catch (Exception) { }
        return sum;
    }

    public static async System.Threading.Tasks.Task<int> AsyncRun(
        System.Collections.Generic.IAsyncEnumerable<int> items)
    {
        int sum = 0;
        await foreach (var asyncEntry in items)
            sum += asyncEntry;
        return sum;
    }
}
