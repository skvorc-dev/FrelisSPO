```

BenchmarkDotNet v0.15.8, Linux Ubuntu 26.04.1 LTS (Resolute Raccoon)
Intel Core i5-7500T CPU 2.70GHz (Max: 3.15GHz) (Kaby Lake), 1 CPU, 4 logical and 4 physical cores
.NET SDK 10.0.116
  [Host]     : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v3
  Job-WTPILD : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v3

InvocationCount=1  IterationCount=50  UnrollFactor=1  
WarmupCount=150  

```
| Method    | Count | Mean        | Error       | StdDev      | Ratio | RatioSD | Gen0      | Allocated   | Alloc Ratio |
|---------- |------ |------------:|------------:|------------:|------:|--------:|----------:|------------:|------------:|
| **FrelisSPO** | **1**     |    **220.8 μs** |    **17.25 μs** |    **34.44 μs** |  **1.02** |    **0.22** |         **-** |     **8.22 KB** |        **1.00** |
| Dapper    | 1     |    154.6 μs |    14.79 μs |    29.88 μs |  0.72 |    0.17 |         - |      5.1 KB |        0.62 |
| EFCore    | 1     |    843.4 μs |    16.89 μs |    33.74 μs |  3.90 |    0.58 |         - |    76.16 KB |        9.27 |
|           |       |             |             |             |       |         |           |             |             |
| **FrelisSPO** | **1000**  |  **6,199.6 μs** |    **87.98 μs** |   **171.59 μs** |  **1.00** |    **0.04** |         **-** |  **2219.28 KB** |        **1.00** |
| Dapper    | 1000  |  6,365.2 μs |    31.14 μs |    60.00 μs |  1.03 |    0.03 |         - |  2697.45 KB |        1.22 |
| EFCore    | 1000  | 31,844.8 μs | 1,040.85 μs | 2,054.53 μs |  5.14 |    0.36 | 1000.0000 | 12028.57 KB |        5.42 |
