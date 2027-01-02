```

BenchmarkDotNet v0.15.8, Linux Ubuntu 26.04.1 LTS (Resolute Raccoon)
Intel Core i5-7500T CPU 2.70GHz (Max: 3.18GHz) (Kaby Lake), 1 CPU, 4 logical and 4 physical cores
.NET SDK 10.0.116
  [Host]     : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v3
  DefaultJob : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v3


```
| Method    | Mean     | Error   | StdDev  | Ratio | RatioSD | Gen0    | Allocated | Alloc Ratio |
|---------- |---------:|--------:|--------:|------:|--------:|--------:|----------:|------------:|
| FrelisSPO | 105.0 μs | 0.59 μs | 0.52 μs |  1.00 |    0.01 |  8.3008 |   25.8 KB |        1.00 |
| Dapper    | 100.7 μs | 0.32 μs | 0.28 μs |  0.96 |    0.01 |  4.1504 |  12.95 KB |        0.50 |
| EFCore    | 305.2 μs | 1.67 μs | 1.39 μs |  2.91 |    0.02 | 31.2500 |  97.15 KB |        3.76 |
