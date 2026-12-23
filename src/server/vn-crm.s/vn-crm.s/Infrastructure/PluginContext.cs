using System;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.PluginTelemetry;

namespace vn_crm.s.Infrastructure
{
    internal sealed class PluginContext
    {
        private readonly IServiceProvider serviceProvider;
        internal ILogger Telemetry => serviceProvider.GetService(typeof(ILogger)) as ILogger;
        public IPluginExecutionContext Context { get; }
        public ITracingService Tracing { get; }
        public IOrganizationServiceFactory ServiceFactory { get; }
        public IOrganizationService Service { get; }

        internal PluginContext WithService(IOrganizationService service) => new PluginContext(this, service);

        private PluginContext(PluginContext original, IOrganizationService service)
        {
            serviceProvider = original.serviceProvider;
            Context = original.Context;
            Tracing = original.Tracing;
            ServiceFactory = original.ServiceFactory;
            Service = service;
        }

        public PluginContext(IServiceProvider serviceProvider)
        {
            if (serviceProvider == null)
            {
                throw new ArgumentNullException(
                    nameof(serviceProvider));
            }

            this.serviceProvider = serviceProvider;
            Context = (IPluginExecutionContext)
                serviceProvider.GetService(
                    typeof(IPluginExecutionContext));

            Tracing = (ITracingService)
                serviceProvider.GetService(
                    typeof(ITracingService));

            ServiceFactory = (IOrganizationServiceFactory)
                serviceProvider.GetService(
                    typeof(IOrganizationServiceFactory));

            Service = ServiceFactory.CreateOrganizationService(
                Context.UserId);
        }
    }
}