```

BenchmarkDotNet v0.15.8, Linux Ubuntu 26.04.1 LTS (Resolute Raccoon)
Intel Core i5-7500T CPU 2.70GHz (Max: 3.15GHz) (Kaby Lake), 1 CPU, 4 logical and 4 physical cores
.NET SDK 10.0.114
  [Host]     : .NET 10.0.14 (10.0.14, 10.0.1426.52326), X64 RyuJIT x86-64-v3
  DefaultJob : .NET 10.0.14 (10.0.14, 10.0.1426.52326), X64 RyuJIT x86-64-v3


```
| Method     | Mean     | Error    | StdDev   | Ratio | RatioSD | Gen0    | Allocated | Alloc Ratio |
|----------- |---------:|---------:|---------:|------:|--------:|--------:|----------:|------------:|
| FrankenSPO | 284.2 μs |  5.62 μs |  5.52 μs |  1.00 |    0.03 | 20.5078 |  65.37 KB |        1.00 |
| Dapper     | 320.6 μs |  2.54 μs |  2.25 μs |  1.13 |    0.02 | 16.6016 |  52.34 KB |        0.80 |
| EFCore     | 556.6 μs | 10.77 μs | 15.10 μs |  1.96 |    0.06 | 44.9219 | 139.07 KB |        2.13 |
