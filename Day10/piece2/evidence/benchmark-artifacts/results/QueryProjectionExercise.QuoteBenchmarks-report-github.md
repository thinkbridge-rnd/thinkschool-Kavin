```

BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10251)
AMD Ryzen 5 7430U with Radeon Graphics 2.30GHz, 1 CPU, 12 logical and 6 physical cores
.NET SDK 10.0.404
  [Host]     : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v3
  Job-KNKHQP : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v3

IterationCount=20  RunStrategy=Throughput  WarmupCount=5  

```
| Method                           | Mean     | Error    | StdDev   | Ratio | RatioSD | Gen0    | Allocated | Alloc Ratio |
|--------------------------------- |---------:|---------:|---------:|------:|--------:|--------:|----------:|------------:|
| &#39;Whole Quote entity (5 columns)&#39; | 16.29 ms | 0.228 ms | 0.263 ms |  1.00 |    0.02 | 62.5000 |  763.5 KB |        1.00 |
| &#39;DTO projection (3 columns)&#39;     | 15.85 ms | 0.236 ms | 0.272 ms |  0.97 |    0.02 | 62.5000 | 667.13 KB |        0.87 |
