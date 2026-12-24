FROM mcr.microsoft.com/dotnet/aspnet:11.0-preview AS base
WORKDIR /app
EXPOSE 8080

FROM mcr.microsoft.com/dotnet/sdk:11.0-preview AS build
WORKDIR /src
COPY ["sap-mock.csproj", "./"]
RUN dotnet restore "sap-mock.csproj"
COPY . .
RUN dotnet publish "sap-mock.csproj" -c Release -o /app/publish /p:UseAppHost=false

FROM base AS final
WORKDIR /app
COPY --from=build /app/publish .
VOLUME ["/app/data"]
ENV ASPNETCORE_URLS=http://+:8080
ENV SapMock__DataDirectory=/app/data
ENTRYPOINT ["dotnet", "sap-mock.dll"]

