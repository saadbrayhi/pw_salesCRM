using System;
using Microsoft.Xrm.Sdk;

namespace vn_crm.s.Infrastructure
{
    internal sealed class PluginContext
    {
        public IPluginExecutionContext Context { get; }
        public ITracingService Tracing { get; }
        public IOrganizationServiceFactory ServiceFactory { get; }
        public IOrganizationService Service { get; }

        public PluginContext(IServiceProvider serviceProvider)
        {
            if (serviceProvider == null)
            {
                throw new ArgumentNullException(
                    nameof(serviceProvider));
            }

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