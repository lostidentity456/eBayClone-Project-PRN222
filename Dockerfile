# Build
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY . .
RUN dotnet restore src/CloneEbay.Web/CloneEbay.Web.csproj
RUN dotnet publish src/CloneEbay.Web/CloneEbay.Web.csproj -c Release -o /app --no-restore

# Run
FROM mcr.microsoft.com/dotnet/aspnet:11.0
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production
EXPOSE 8080
# No HEALTHCHECK here: the runtime image has no wget/curl. Kubernetes and the CI use GET /health.
ENTRYPOINT ["dotnet", "CloneEbay.Web.dll"]
