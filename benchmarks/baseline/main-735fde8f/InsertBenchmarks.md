```

BenchmarkDotNet v0.15.8, Linux Ubuntu 26.04.1 LTS (Resolute Raccoon)
Intel Core i5-7500T CPU 2.70GHz (Max: 3.18GHz) (Kaby Lake), 1 CPU, 4 logical and 4 physical cores
.NET SDK 10.0.116
  [Host]     : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v3
  Job-CNUJVU : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v3

InvocationCount=1  UnrollFactor=1  

```
| Method    | Count | Mean        | Error     | StdDev      | Ratio | RatioSD | Gen0      | Allocated   | Alloc Ratio |
|---------- |------ |------------:|----------:|------------:|------:|--------:|----------:|------------:|------------:|
| **FrelisSPO** | **1**     |    **253.0 μs** |  **10.99 μs** |    **32.06 μs** |  **1.02** |    **0.19** |         **-** |     **8.22 KB** |        **1.00** |
| Dapper    | 1     |    176.2 μs |  13.06 μs |    38.09 μs |  0.71 |    0.18 |         - |      5.1 KB |        0.62 |
| EFCore    | 1     |    982.1 μs |  28.62 μs |    81.18 μs |  3.95 |    0.62 |         - |    76.16 KB |        9.27 |
|           |       |             |           |             |       |         |           |             |             |
| **FrelisSPO** | **1000**  | **18,826.8 μs** | **363.43 μs** |   **322.17 μs** |  **1.00** |    **0.02** |         **-** |  **2305.44 KB** |        **1.00** |
| Dapper    | 1000  |  6,678.0 μs |  86.21 μs |   189.22 μs |  0.35 |    0.01 |         - |  2697.45 KB |        1.17 |
| EFCore    | 1000  | 32,416.4 μs | 854.72 μs | 2,368.42 μs |  1.72 |    0.13 | 1000.0000 | 12028.57 KB |        5.22 |
