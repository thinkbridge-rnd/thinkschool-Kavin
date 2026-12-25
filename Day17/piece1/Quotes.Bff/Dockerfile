# syntax=docker/dockerfile:1
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Quotes.Bff.csproj .
RUN dotnet restore
COPY . .
RUN dotnet publish Quotes.Bff.csproj -c Release -o /app --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_URLS=http://+:8080 \
    DOTNET_EnableDiagnostics=0
EXPOSE 8080
# The aspnet image ships a non-root "app" user (UID 64198).
USER $APP_UID
ENTRYPOINT ["dotnet", "Quotes.Bff.dll"]
