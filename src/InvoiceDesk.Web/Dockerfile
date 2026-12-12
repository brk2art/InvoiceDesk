# Build: the SDK image compiles and publishes the app
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /repo
COPY . .
RUN dotnet publish src/InvoiceDesk.Web -c Release -o /app

# Run: only the ASP.NET runtime and the published files (listens on port 8080)
FROM mcr.microsoft.com/dotnet/aspnet:11.0
WORKDIR /app
COPY --from=build /app .
ENTRYPOINT ["dotnet", "InvoiceDesk.Web.dll"]