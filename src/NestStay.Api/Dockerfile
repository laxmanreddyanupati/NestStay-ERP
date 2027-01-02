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
# A new volume mounted here takes this owner, so the app can write to it without being root.
RUN mkdir /data && chown $APP_UID:$APP_UID /data
USER $APP_UID
# The image has no curl. Bash can ask by itself.
HEALTHCHECK --interval=15s --timeout=5s --start-period=60s --start-interval=2s --retries=4 \
    CMD ["bash", "-c", "exec 3<>/dev/tcp/127.0.0.1/${PORT:-10000} && printf 'GET /ready HTTP/1.0\\r\\n\\r\\n' >&3 && head -n 1 <&3 | grep -q ' 200 '"]
ENTRYPOINT ["dotnet", "NestStay.Api.dll"]
