FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY . .
RUN dotnet publish src/api/Hcm.Api -c Release -o /app
FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=build /app .
COPY db/migrations ./db/migrations
ENV ASPNETCORE_URLS=http://+:8080 MigrationsDir=db/migrations SeedDemo=false
EXPOSE 8080
ENTRYPOINT ["dotnet", "Hcm.Api.dll"]
