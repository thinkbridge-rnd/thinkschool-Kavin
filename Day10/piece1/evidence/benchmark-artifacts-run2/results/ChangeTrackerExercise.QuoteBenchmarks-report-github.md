```

BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10251)
AMD Ryzen 5 7430U with Radeon Graphics 2.30GHz, 1 CPU, 12 logical and 6 physical cores
.NET SDK 10.0.404
  [Host]     : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v3
  Job-KNKHQP : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v3

IterationCount=20  RunStrategy=Throughput  WarmupCount=5  

```
| Method                       | Mean     | Error    | StdDev   | Ratio | RatioSD | Gen0      | Gen1     | Gen2     | Allocated | Alloc Ratio |
|----------------------------- |---------:|---------:|---------:|------:|--------:|----------:|---------:|---------:|----------:|------------:|
| AsTracking().ToListAsync()   | 51.51 ms | 4.609 ms | 5.307 ms |  1.01 |    0.14 | 1888.8889 | 888.8889 | 444.4444 |  14.34 MB |        1.00 |
| AsNoTracking().ToListAsync() | 33.14 ms | 1.924 ms | 2.215 ms |  0.65 |    0.07 | 1000.0000 | 562.5000 | 187.5000 |   6.66 MB |        0.46 |
