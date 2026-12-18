FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /src
COPY ["PayLink.Shared/PayLink.Shared.csproj", "PayLink.Shared/"]
COPY ["PayLinkApi/PayLinkApi.csproj", "PayLinkApi/"]
COPY ["PayLink.Reconciliation.Worker/PayLink.Reconciliation.Worker.csproj", "PayLink.Reconciliation.Worker/"]
RUN dotnet restore "PayLink.Reconciliation.Worker/PayLink.Reconciliation.Worker.csproj"
COPY . .
RUN dotnet publish "PayLink.Reconciliation.Worker/PayLink.Reconciliation.Worker.csproj" -c Release -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:9.0 AS final
WORKDIR /app
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "PayLink.Reconciliation.Worker.dll"]
