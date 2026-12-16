FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /src
COPY ["MockBillers/MockBillers.csproj", "MockBillers/"]
RUN dotnet restore "MockBillers/MockBillers.csproj"
COPY ["MockBillers/", "MockBillers/"]
RUN dotnet publish "MockBillers/MockBillers.csproj" -c Release -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:9.0 AS final
WORKDIR /app
EXPOSE 8080
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "MockBillers.dll"]
