@description('Environment name used as a suffix for resources.')
param environmentName string

@description('Azure region for all resources.')
param location string = resourceGroup().location

@description('App Service plan SKU (B1 is a low-cost baseline).')
@allowed([
  'B1'
  'S1'
])
param appServicePlanSkuName string = 'B1'

@secure()
@description('Full PostgreSQL connection string (e.g. from Neon or any Postgres provider).')
param postgresConnectionString string

@description('JWT audience for App.Web.')
param jwtAudience string = 'habitinator-clients'

@secure()
@description('JWT signing key for App.Web (minimum 32 chars recommended).')
param jwtSigningKey string

@description('Seeded demo user email.')
param demoUserEmail string = 'guest@habitinator.local'

@secure()
@description('Seeded demo user password.')
param demoUserPassword string

@description('OTLP endpoint for OpenTelemetry. Empty disables export.')
param otlpEndpoint string = ''

@description('SMTP host for password reset email. Empty disables reset email. Production logs a warning without the link.')
param smtpHost string = ''

@description('SMTP port. Use 587. App Service blocks outbound port 25.')
param smtpPort string = '587'

@secure()
@description('SMTP username. Empty for an anonymous relay.')
param smtpUsername string = ''

@secure()
@description('SMTP password. Empty for an anonymous relay.')
param smtpPassword string = ''

@description('From address on password reset email. The provider must verify this address or its domain.')
param smtpFrom string = 'no-reply@habitinator.app'

var normalizedEnv = toLower(replace(environmentName, '_', '-'))
// App Service app names are globally unique. Delete any other site using this name before provisioning.
var webAppName = 'app-habitinator-${normalizedEnv}'
// Must match the App Service default hostname so tokens validate for this deployment.
var jwtIssuerUrl = 'https://${webAppName}.azurewebsites.net'
var appServicePlanName = 'asp-habitinator-${normalizedEnv}'
var smtpAppSettings = empty(smtpHost) ? [] : [
  {
    name: 'Smtp__Host'
    value: smtpHost
  }
  {
    name: 'Smtp__Port'
    value: smtpPort
  }
  {
    name: 'Smtp__Username'
    value: smtpUsername
  }
  {
    name: 'Smtp__Password'
    value: smtpPassword
  }
  {
    name: 'Smtp__From'
    value: smtpFrom
  }
]

resource appServicePlan 'Microsoft.Web/serverfarms@2023-12-01' = {
  name: appServicePlanName
  location: location
  sku: {
    name: appServicePlanSkuName
    tier: appServicePlanSkuName == 'B1' ? 'Basic' : 'Standard'
    size: appServicePlanSkuName
    capacity: 1
  }
  kind: 'linux'
  properties: {
    reserved: true
  }
}

resource web 'Microsoft.Web/sites@2023-12-01' = {
  name: webAppName
  location: location
  kind: 'app,linux'
  identity: {
    type: 'SystemAssigned'
  }
  tags: {
    'azd-service-name': 'web'
    'azd-env-name': environmentName
  }
  properties: {
    serverFarmId: appServicePlan.id
    httpsOnly: true
    clientCertEnabled: false
    siteConfig: {
      // The app ships self-contained, so the platform runtime is metadata only.
      // Keep a version Azure supports to avoid blocking provisioning.
      linuxFxVersion: 'DOTNETCORE|10.0'
      appCommandLine: 'chmod +x App.Web && ./App.Web'
      minTlsVersion: '1.2'
      // Let Neon scale to zero. alwaysOn false plus liveness-only probe allows
      // both App Service and Postgres to idle. Ready probe with DB check kept
      // compute active 24x7 and burned the 100 CU-hour Free quota mid-month.
      alwaysOn: false
      healthCheckPath: '/health'
      appSettings: concat([
        {
          name: 'ASPNETCORE_ENVIRONMENT'
          value: 'Production'
        }
        {
          name: 'ConnectionStrings__DefaultConnection'
          value: postgresConnectionString
        }
        {
          name: 'Jwt__Issuer'
          value: jwtIssuerUrl
        }
        {
          name: 'Jwt__Audience'
          value: jwtAudience
        }
        {
          name: 'Jwt__SigningKey'
          value: jwtSigningKey
        }
        {
          name: 'DemoUser__Email'
          value: demoUserEmail
        }
        {
          name: 'DemoUser__Password'
          value: demoUserPassword
        }
        {
          name: 'OTEL_EXPORTER_OTLP_ENDPOINT'
          value: otlpEndpoint
        }
        {
          name: 'APPLICATIONINSIGHTS_CONNECTION_STRING'
          value: insights.properties.ConnectionString
        }
      ], smtpAppSettings)
    }
  }
}

resource authSettings 'Microsoft.Web/sites/config@2023-12-01' = {
  parent: web
  name: 'authsettingsv2'
  properties: {
    platform: {
      enabled: false
    }
  }
}

resource workspace 'Microsoft.OperationalInsights/workspaces@2022-10-01' = {
  name: 'log-habitinator-${normalizedEnv}'
  location: location
  properties: {
    sku: {
      name: 'PerGB2018'
    }
    retentionInDays: 30
  }
}

resource insights 'Microsoft.Insights/components@2020-02-02' = {
  name: 'appi-habitinator-${normalizedEnv}'
  location: location
  kind: 'web'
  properties: {
    Application_Type: 'web'
    WorkspaceResourceId: workspace.id
  }
}

output AZURE_WEBAPP_NAME string = web.name
output AZURE_WEBAPP_URL string = 'https://${web.properties.defaultHostName}'
output PRODUCTION_API_BASE_URL string = 'https://${web.properties.defaultHostName}'
output PRODUCTION_WEB_URL string = 'https://${web.properties.defaultHostName}'
