#!/bin/bash
cd /c/Users/Kavin/thinkschool-Kavin-d5p6a2/QuotesApi
for i in $(seq 1 12); do
  echo "run $i integration Resilience (parallel classes):"; dotnet test Quotes.Tests.Integration/Quotes.Tests.Integration.csproj -c Release --no-build --filter "FullyQualifiedName~Quotes.Tests.Integration.Resilience" 2>&1 | grep -E "^(Passed|Failed)!|Failed "
done
for i in 1 2 3; do
  echo "run $i WHOLE integration project:"; dotnet test Quotes.Tests.Integration/Quotes.Tests.Integration.csproj -c Release --no-build 2>&1 | grep -E "^(Passed|Failed)!|Failed "
done
for i in 1 2 3 4 5 6; do
  echo "run $i unit Http:"; dotnet test Quotes.Tests.Unit/Quotes.Tests.Unit.csproj -c Release --no-build --filter "FullyQualifiedName~Quotes.Tests.Unit.Http" 2>&1 | grep -E "^(Passed|Failed)!|Failed "
done
echo FINISHED
