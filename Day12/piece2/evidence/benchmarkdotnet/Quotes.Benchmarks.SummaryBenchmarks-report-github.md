```

BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10251)
AMD Ryzen 5 7430U with Radeon Graphics 2.30GHz, 1 CPU, 12 logical and 6 physical cores
.NET SDK 10.0.404
  [Host]        : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v3
  LaunchCount=1 : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v3

Job=LaunchCount=1  MinIterationTime=100ms  IterationCount=30  
LaunchCount=1  WarmupCount=5  

```
| Method              | Size | Page | Mean        | Error     | StdDev    | Median      | P95         | Ratio | RatioSD | Allocated | Alloc Ratio |
|-------------------- |----- |----- |------------:|----------:|----------:|------------:|------------:|------:|--------:|----------:|------------:|
| AdoNetWithDapperSql | 10   | 1    |    55.90 ms |  1.347 ms |  2.016 ms |    55.01 ms |    59.84 ms |  0.93 |    0.06 |  11.48 KB |        0.08 |
| AdoNetWithEfSql     | 10   | 1    |    57.37 ms |  2.254 ms |  3.374 ms |    55.88 ms |    63.43 ms |  0.96 |    0.07 |   9.89 KB |        0.07 |
| DapperHandler       | 10   | 1    |    59.20 ms |  2.706 ms |  4.050 ms |    57.42 ms |    65.74 ms |  0.99 |    0.08 |  84.63 KB |        0.60 |
| EfHandler           | 10   | 1    |    59.99 ms |  2.160 ms |  3.166 ms |    59.60 ms |    65.51 ms |  1.00 |    0.07 | 141.23 KB |        1.00 |
|                     |      |      |             |           |           |             |             |       |         |           |             |
| AdoNetWithDapperSql | 10   | 10   |    53.38 ms |  0.700 ms |  0.982 ms |    53.12 ms |    55.11 ms |  0.10 |    0.00 |  11.35 KB |        0.08 |
| DapperHandler       | 10   | 10   |    53.86 ms |  0.689 ms |  0.988 ms |    53.77 ms |    55.33 ms |  0.11 |    0.00 |  84.38 KB |        0.59 |
| AdoNetWithEfSql     | 10   | 10   |   504.20 ms |  4.537 ms |  6.360 ms |   501.44 ms |   517.39 ms |  0.99 |    0.01 |   9.84 KB |        0.07 |
| EfHandler           | 10   | 10   |   509.21 ms |  2.460 ms |  3.449 ms |   509.84 ms |   514.38 ms |  1.00 |    0.01 |  142.7 KB |        1.00 |
|                     |      |      |             |           |           |             |             |       |         |           |             |
| AdoNetWithEfSql     | 100  | 1    |   501.79 ms |  1.810 ms |  2.596 ms |   501.19 ms |   506.18 ms |  0.99 |    0.01 |  64.42 KB |        0.30 |
| AdoNetWithDapperSql | 100  | 1    |   504.87 ms |  2.693 ms |  3.775 ms |   504.25 ms |   512.20 ms |  1.00 |    0.01 |  66.02 KB |        0.31 |
| DapperHandler       | 100  | 1    |   505.41 ms |  3.800 ms |  5.202 ms |   503.39 ms |   516.58 ms |  1.00 |    0.01 | 122.43 KB |        0.57 |
| EfHandler           | 100  | 1    |   506.56 ms |  3.143 ms |  4.606 ms |   505.45 ms |   514.36 ms |  1.00 |    0.01 | 216.27 KB |        1.00 |
|                     |      |      |             |           |           |             |             |       |         |           |             |
| DapperHandler       | 100  | 10   |   505.34 ms |  4.583 ms |  6.573 ms |   503.27 ms |   517.89 ms |  0.10 |    0.00 | 122.63 KB |        0.57 |
| AdoNetWithDapperSql | 100  | 10   |   536.01 ms | 10.366 ms | 14.867 ms |   536.84 ms |   555.08 ms |  0.11 |    0.00 |  66.21 KB |        0.31 |
| AdoNetWithEfSql     | 100  | 10   | 4,964.83 ms | 20.093 ms | 27.503 ms | 4,959.13 ms | 5,027.30 ms |  0.99 |    0.02 |  64.71 KB |        0.30 |
| EfHandler           | 100  | 10   | 5,025.39 ms | 60.835 ms | 79.102 ms | 5,003.21 ms | 5,180.87 ms |  1.00 |    0.02 | 215.45 KB |        1.00 |
