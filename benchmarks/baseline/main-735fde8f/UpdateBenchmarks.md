```

BenchmarkDotNet v0.15.8, Linux Ubuntu 26.04.1 LTS (Resolute Raccoon)
Intel Core i5-7500T CPU 2.70GHz (Max: 3.18GHz) (Kaby Lake), 1 CPU, 4 logical and 4 physical cores
.NET SDK 10.0.116
  [Host]     : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v3
  Job-CNUJVU : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v3

InvocationCount=1  UnrollFactor=1  

```
| Method    | Mean      | Error     | StdDev    | Ratio | RatioSD | Allocated | Alloc Ratio |
|---------- |----------:|----------:|----------:|------:|--------:|----------:|------------:|
| FrelisSPO |  2.484 ms | 0.0439 ms | 0.0411 ms |  1.00 |    0.02 | 173.23 KB |        1.00 |
| Dapper    |  1.219 ms | 0.0243 ms | 0.0270 ms |  0.49 |    0.01 |  205.3 KB |        1.19 |
| EFCore    | 11.490 ms | 0.9386 ms | 2.7529 ms |  4.63 |    1.11 | 948.52 KB |        5.48 |
