```

BenchmarkDotNet v0.15.8, Linux Ubuntu 26.04.1 LTS (Resolute Raccoon)
Intel Core i5-7500T CPU 2.70GHz (Max: 3.14GHz) (Kaby Lake), 1 CPU, 4 logical and 4 physical cores
.NET SDK 10.0.116
  [Host]     : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v3
  DefaultJob : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v3


```
| Method     | Mean     | Error   | StdDev  | Ratio | RatioSD | Gen0    | Allocated | Alloc Ratio |
|----------- |---------:|--------:|--------:|------:|--------:|--------:|----------:|------------:|
| FrankenSPO | 273.0 μs | 3.37 μs | 2.99 μs |  1.00 |    0.01 | 20.5078 |  65.57 KB |        1.00 |
| Dapper     | 295.9 μs | 1.68 μs | 1.49 μs |  1.08 |    0.01 | 16.6016 |  52.34 KB |        0.80 |
| EFCore     | 519.7 μs | 8.50 μs | 7.54 μs |  1.90 |    0.03 | 44.9219 | 139.07 KB |        2.12 |
