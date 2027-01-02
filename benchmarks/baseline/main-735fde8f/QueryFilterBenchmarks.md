```

BenchmarkDotNet v0.15.8, Linux Ubuntu 26.04.1 LTS (Resolute Raccoon)
Intel Core i5-7500T CPU 2.70GHz (Max: 3.18GHz) (Kaby Lake), 1 CPU, 4 logical and 4 physical cores
.NET SDK 10.0.116
  [Host]     : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v3
  DefaultJob : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v3


```
| Method    | Mean     | Error   | StdDev  | Ratio | Gen0    | Allocated | Alloc Ratio |
|---------- |---------:|--------:|--------:|------:|--------:|----------:|------------:|
| FrelisSPO | 257.8 μs | 1.12 μs | 0.94 μs |  1.00 | 21.4844 |  65.84 KB |        1.00 |
| Dapper    | 278.1 μs | 1.47 μs | 1.30 μs |  1.08 | 16.6016 |  52.34 KB |        0.79 |
| EFCore    | 483.8 μs | 2.27 μs | 1.90 μs |  1.88 | 44.9219 | 139.07 KB |        2.11 |
