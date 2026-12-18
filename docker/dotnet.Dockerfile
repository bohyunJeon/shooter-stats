# .NET 이미지 두 개(api, generator)를 한 파일에서 만든다. 빌드 컨텍스트는 저장소 루트.
#   docker build -f docker/dotnet.Dockerfile --target api .
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY src/ShooterStats.Api/ShooterStats.Api.csproj src/ShooterStats.Api/
COPY src/ShooterStats.Generator/ShooterStats.Generator.csproj src/ShooterStats.Generator/
RUN dotnet restore src/ShooterStats.Api/ShooterStats.Api.csproj \
 && dotnet restore src/ShooterStats.Generator/ShooterStats.Generator.csproj
COPY src/ShooterStats.Api/ src/ShooterStats.Api/
COPY src/ShooterStats.Generator/ src/ShooterStats.Generator/
RUN dotnet publish src/ShooterStats.Api -c Release --no-restore -o /out/api \
 && dotnet publish src/ShooterStats.Generator -c Release --no-restore -o /out/generator

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS api
WORKDIR /app
COPY --from=build /out/api .
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "ShooterStats.Api.dll"]

FROM mcr.microsoft.com/dotnet/runtime:11.0 AS generator
WORKDIR /app
COPY --from=build /out/generator .
# 심어 둔 이상 플레이어 목록은 /app/data 에 쓴다 (compose 에서 ./data 를 붙인다)
ENTRYPOINT ["dotnet", "ShooterStats.Generator.dll"]
