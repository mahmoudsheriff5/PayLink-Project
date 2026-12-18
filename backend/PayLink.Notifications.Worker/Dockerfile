FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /src
COPY ["PayLink.Shared/PayLink.Shared.csproj", "PayLink.Shared/"]
COPY ["PayLinkApi/PayLinkApi.csproj", "PayLinkApi/"]
COPY ["PayLink.Notifications.Worker/PayLink.Notifications.Worker.csproj", "PayLink.Notifications.Worker/"]
RUN dotnet restore "PayLink.Notifications.Worker/PayLink.Notifications.Worker.csproj"
COPY . .
RUN dotnet publish "PayLink.Notifications.Worker/PayLink.Notifications.Worker.csproj" -c Release -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:9.0 AS final
WORKDIR /app
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "PayLink.Notifications.Worker.dll"]
