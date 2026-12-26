// Quotes API on Azure Container Apps, deployed with the Azure Developer CLI (azd).
//
// Scope: the EXISTING resource group (thinkschool-rg). This template does not create or change
// the resource group or the Container Apps environment; it only references the environment.
//
// New resources: a Basic container registry, a user-assigned managed identity, an AcrPull role
// assignment on the registry, the container app, and (Day 5 piece 5) a Log Analytics workspace
// with a workspace-based Application Insights component that the app exports telemetry to.
// No Key Vault is created: the connection string reaches the app as a Container Apps secret.
//
// Two stages, because the app needs an image that already exists in the registry:
//   1. quotesApiImageName empty  -> registry, identity and role assignment only (no app).
//   2. quotesApiImageName set    -> the container app is created with that real image, the
//                                   signing key and the /health probes in its first revision.
// There is no placeholder image, so no secret is ever given to a container that is not the API.
targetScope = 'resourceGroup'

// Safety guards: a deployment into any other group or region fails validation instead of
// creating resources there.
@allowed([
  'thinkschool-rg'
])
@description('Must be the existing resource group. azd passes its AZURE_RESOURCE_GROUP value, the same value it deploys into.')
param resourceGroupName string

@allowed([
  'centralindia'
])
@description('Region of the existing Container Apps environment and of every new resource.')
param location string = 'centralindia'

@description('azd environment name. Used only for tags.')
param environmentName string

@description('Name of the EXISTING Container Apps environment to reuse.')
param containerAppsEnvironmentName string = 'thinkschool-env'

@description('Globally unique registry name (alphanumeric, 5 to 50 characters).')
param containerRegistryName string = 'thinkschoolkavinacr'

param containerAppName string = 'quotes-api'

// 44 characters is the encoded length of the smallest valid key (32 bytes). Bicep cannot decode
// Base64 to bytes, so this is a floor only. The decoded length is checked before deployment
// (see Day5/piece4/README.md) and the application validates the key again at startup.
@secure()
@minLength(44)
@description('Base64 JWT signing key, at least 32 bytes decoded. Supplied by azd from its local, git-ignored environment. Stored as a Container Apps secret.')
param jwtSigningKey string

@description('Real image in the registry. Empty means stage 1: do not create the app yet.')
param quotesApiImageName string = ''

@description('Name of the Log Analytics workspace that stores the Application Insights data.')
param logAnalyticsWorkspaceName string = 'log-thinkschool-quotes'

@description('Name of the Application Insights component.')
param applicationInsightsName string = 'appi-thinkschool-quotes'

var deployApp = !empty(quotesApiImageName)
var targetPort = 8080

// Non-sensitive tags for the resources created here. The existing resource group and
// environment are not modified.
var tags = {
  'azd-env-name': environmentName
  project: 'thinkschool'
  assessment: 'day5-piece4'
  'managed-by': 'azd'
}

// Monitoring resources belong to Day 5 piece 5, so the piece 4 cleanup query
// (tag assessment=day5-piece4) keeps returning only the piece 4 resources.
var monitoringTags = union(tags, {
  assessment: 'day5-piece5'
})

// Built-in role: AcrPull (pull images only). It is honored only in the registry's legacy
// permissions mode, which is pinned below.
var acrPullRoleId = '7f951dda-4ed3-4680-a7ca-43fe172d538d'

resource environment 'Microsoft.App/managedEnvironments@2024-03-01' existing = {
  name: containerAppsEnvironmentName
}

resource registry 'Microsoft.ContainerRegistry/registries@2025-11-01' = {
  name: containerRegistryName
  location: location
  tags: tags
  sku: {
    name: 'Basic'
  }
  properties: {
    // No admin user (no shared registry password) and no anonymous pull (off by default).
    adminUserEnabled: false
    publicNetworkAccess: 'Enabled'
    // Pinned so the choice is explicit: AcrPull for pulling, and Owner/Contributor can push.
    // The ABAC mode would ignore AcrPull and need different roles.
    roleAssignmentMode: 'LegacyRegistryPermissions'
  }
}

// Monitoring for a training assessment, kept deliberately small:
//  - 30 days retention is the minimum for this pricing tier, so there is nothing cheaper to pick.
//  - A daily ingestion cap of 0.1 GB bounds the worst-case cost. Telemetry stops for the rest
//    of the day if it is reached; the API's real volume is a small fraction of that.
//  - No sampling here: the app exports everything (ApplicationInsights__SamplingRatio=1), so
//    every request of the exercise is visible. The cap is the cost control, not sampling.
resource workspace 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: logAnalyticsWorkspaceName
  location: location
  tags: monitoringTags
  properties: {
    sku: {
      name: 'PerGB2018'
    }
    retentionInDays: 30
    workspaceCapping: {
      dailyQuotaGb: json('0.1')
    }
    publicNetworkAccessForIngestion: 'Enabled'
    publicNetworkAccessForQuery: 'Enabled'
  }
}

resource applicationInsights 'Microsoft.Insights/components@2020-02-02' = {
  name: applicationInsightsName
  location: location
  tags: monitoringTags
  kind: 'web'
  properties: {
    Application_Type: 'web'
    WorkspaceResourceId: workspace.id
    IngestionMode: 'LogAnalytics'
    RetentionInDays: 30
  }
}

resource identity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: 'id-${containerAppName}'
  location: location
  tags: tags
}

resource acrPull 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(registry.id, identity.id, acrPullRoleId)
  scope: registry
  properties: {
    principalId: identity.properties.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', acrPullRoleId)
  }
}

var httpProbe = {
  path: '/health'
  port: targetPort
}

resource app 'Microsoft.App/containerApps@2024-03-01' = if (deployApp) {
  name: containerAppName
  location: location
  // azd finds the service to deploy to through the azd-service-name tag.
  tags: union(tags, {
    'azd-service-name': 'quotes-api'
  })
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: {
      '${identity.id}': {}
    }
  }
  properties: {
    managedEnvironmentId: environment.id
    workloadProfileName: 'Consumption'
    configuration: {
      // One active revision. Blue-green or canary would need 'Multiple'.
      activeRevisionsMode: 'Single'
      ingress: {
        external: true
        targetPort: targetPort
        transport: 'auto'
        allowInsecure: false
      }
      registries: [
        {
          server: registry.properties.loginServer
          identity: identity.id
        }
      ]
      secrets: [
        {
          name: 'jwt-signing-key'
          value: jwtSigningKey
        }
        // The connection string only allows sending telemetry to this one component; it grants
        // no read access. It is still kept as a secret so it never appears in the app's
        // plain environment settings.
        {
          name: 'appinsights-connection-string'
          value: applicationInsights.properties.ConnectionString
        }
      ]
    }
    template: {
      containers: [
        {
          name: 'quotes-api'
          image: quotesApiImageName
          resources: {
            // 0.5 vCPU: BCrypt (work factor 12) sign-in took 1.2-1.3 s server-side at 0.25 vCPU and
            // about 0.6 s at 0.5 vCPU. The work factor is deliberately NOT lowered.
            cpu: json('0.5')
            memory: '1Gi'
          }
          env: [
            {
              name: 'ASPNETCORE_ENVIRONMENT'
              value: 'Production'
            }
            {
              name: 'Jwt__SigningKey'
              secretRef: 'jwt-signing-key'
            }
            // Application Insights through the existing OpenTelemetry pipeline (no second SDK).
            // "Environment" makes the app read the connection string from the variable below
            // instead of Key Vault, which this deployment does not have.
            {
              name: 'ApplicationInsights__Enabled'
              value: 'true'
            }
            {
              name: 'ApplicationInsights__ConnectionStringSource'
              value: 'Environment'
            }
            {
              name: 'APPLICATIONINSIGHTS_CONNECTION_STRING'
              secretRef: 'appinsights-connection-string'
            }
            {
              name: 'ApplicationInsights__SamplingRatio'
              value: '1'
            }
            // TEMPORARY, assessment only: the container user is not root and cannot write to
            // /app, so SQLite lives in /tmp. The file is lost on restart, redeploy and
            // scale-to-zero, and every replica would have its own copy (hence maxReplicas 1).
            {
              name: 'ConnectionStrings__DefaultConnection'
              value: 'Data Source=/tmp/quotes.db'
            }
          ]
          // The app listens within about a second (observed locally, migrations included).
          // The startup probe allows 5 s x 10 = 50 s before the container is restarted, so a
          // slow cold start is not killed. Liveness tolerates 3 failures 30 s apart (90 s).
          probes: [
            {
              type: 'Startup'
              httpGet: httpProbe
              periodSeconds: 5
              failureThreshold: 10
              timeoutSeconds: 3
            }
            {
              type: 'Liveness'
              httpGet: httpProbe
              periodSeconds: 30
              failureThreshold: 3
              timeoutSeconds: 3
            }
            {
              type: 'Readiness'
              httpGet: httpProbe
              periodSeconds: 10
              failureThreshold: 3
              timeoutSeconds: 3
            }
          ]
        }
      ]
      scale: {
        // Kept at 1 on purpose: 0 caused 20-45 s cold starts (see Day17/piece1/performance.md).
        minReplicas: 1
        maxReplicas: 1
        rules: [
          {
            name: 'http-concurrency'
            http: {
              metadata: {
                concurrentRequests: '10'
              }
            }
          }
        ]
      }
    }
  }
  dependsOn: [
    acrPull
  ]
}

output AZURE_RESOURCE_GROUP string = resourceGroupName
output AZURE_LOG_ANALYTICS_WORKSPACE_NAME string = workspace.name
output APPLICATIONINSIGHTS_NAME string = applicationInsights.name
// The application ID is not a secret; it is what the query API needs. The connection string is
// deliberately NOT an output, because azd would store it in plain text in its local environment.
output APPLICATIONINSIGHTS_APP_ID string = applicationInsights.properties.AppId
output AZURE_CONTAINER_REGISTRY_ENDPOINT string = registry.properties.loginServer
output AZURE_CONTAINER_REGISTRY_NAME string = registry.name
output AZURE_CONTAINER_APPS_ENVIRONMENT_NAME string = environment.name
output SERVICE_QUOTES_API_NAME string = containerAppName
output SERVICE_QUOTES_API_URI string = deployApp ? 'https://${app!.properties.configuration.ingress.fqdn}' : ''
