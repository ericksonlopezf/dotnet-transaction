// Copyright © Erickson Lopez. MIT License.
using BenchmarkDotNet.Running;

namespace EricksonLopez.Transaction.Benchmarks;

public static class Program
{
    public static void Main(string[] args)
    {
        if (args.Length > 0)
        {
            BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);
        }
        else
        {
            BenchmarkRunner.Run(typeof(Program).Assembly);
        }
    }
}
