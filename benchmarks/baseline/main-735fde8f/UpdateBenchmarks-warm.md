```

BenchmarkDotNet v0.15.8, Linux Ubuntu 26.04.1 LTS (Resolute Raccoon)
Intel Core i5-7500T CPU 2.70GHz (Max: 3.15GHz) (Kaby Lake), 1 CPU, 4 logical and 4 physical cores
.NET SDK 10.0.116
  [Host]     : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v3
  Job-WTPILD : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v3

InvocationCount=1  IterationCount=50  UnrollFactor=1  
WarmupCount=150  

```
| Method    | Mean     | Error     | StdDev    | Ratio | RatioSD | Allocated | Alloc Ratio |
|---------- |---------:|----------:|----------:|------:|--------:|----------:|------------:|
| FrelisSPO | 2.835 ms | 0.0691 ms | 0.1396 ms |  1.00 |    0.07 | 173.38 KB |        1.00 |
| Dapper    | 1.710 ms | 0.0254 ms | 0.0513 ms |  0.60 |    0.03 |  205.3 KB |        1.18 |
| EFCore    | 4.781 ms | 0.1481 ms | 0.2992 ms |  1.69 |    0.13 | 942.27 KB |        5.43 |
