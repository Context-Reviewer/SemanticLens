var counter = new Counter();
counter.Add(3);
counter.Add(2);
Console.WriteLine(counter.Total);

sealed class Counter
{
    private int total;
    public int Total => total;
    public void Add(int amount) => total += Normalize(amount);
    private static int Normalize(int amount) => Math.Max(0, amount);
}
