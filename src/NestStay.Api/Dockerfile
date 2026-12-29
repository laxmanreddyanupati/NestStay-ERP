FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# The context is the repository root so project references resolve consistently.
COPY . .
RUN dotnet restore src/NestStay.Api/NestStay.Api.csproj
RUN dotnet publish src/NestStay.Api/NestStay.Api.csproj \
    --configuration Release \
    --no-restore \
    -p:UseAppHost=false \
    --output /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=10000 \
    ASPNETCORE_ENVIRONMENT=Production
EXPOSE 10000
COPY --from=build /app/publish .
USER $APP_UID
ENTRYPOINT ["dotnet", "NestStay.Api.dll"]
