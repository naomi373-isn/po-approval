# Build:  docker build -t po-approval .
# Run:    docker run -d -p 8080:8080 -v po-data:/app/App_Data --name po-approval po-approval
#         (all data — database, backups, sign-in keys, archive — lives in the po-data volume)
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY PoApproval.csproj .
RUN dotnet restore
COPY . .
RUN dotnet publish -c Release -o /out --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=build /out .
ENV ASPNETCORE_ENVIRONMENT=Production \
    ASPNETCORE_URLS=http://+:8080 \
    ReverseProxy=true
RUN mkdir -p /app/App_Data && chown -R app:app /app/App_Data
USER app
VOLUME /app/App_Data
EXPOSE 8080
HEALTHCHECK --interval=30s --timeout=5s --start-period=20s CMD wget -qO- http://localhost:8080/healthz || exit 1
ENTRYPOINT ["dotnet", "PoApproval.dll"]
