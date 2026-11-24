using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Behaviors;

namespace Modules.Records.Application
{
    public static class DependencyInjection
    {
        public static IServiceCollection AddApplication(this IServiceCollection services)
        {
            services.AddMediatR(cfg =>
            {
                cfg.RegisterServicesFromAssembly(typeof(DependencyInjection).Assembly);
                // Role and demo-mode checks run first, so an unauthorized request does no
                // work at all (issue #125). Demo abuse limits run next, so an over-limit demo
                // request is rejected before any validation or handler work.
                cfg.AddOpenBehavior(typeof(AuthorizationBehavior<,>));
                cfg.AddOpenBehavior(typeof(DemoRateLimitBehavior<,>));
                cfg.AddOpenBehavior(typeof(ValidationBehavior<,>));
                // Innermost: record queries report a timed-out lock as free (issue #127).
                cfg.AddOpenBehavior(typeof(LockExpiryBehavior<,>));
            });

            services.AddTransient<Common.Locks.RecordLockStateResolver>();

            services.AddValidatorsFromAssembly(typeof(DependencyInjection).Assembly);

            // Defaults apply unless a host binds the "Demo:RateLimit" section.
            services.AddOptions<DemoRateLimitOptions>();
            services.AddOptions<DemoModeOptions>();

            // Hosts (Shared.Infrastructure / UI) replace this with a real
            // implementation; the null default keeps consumers safe for tests
            // and background services that don't have a current user.
            services.TryAddScoped<ICurrentUserContext, NullCurrentUserContext>();

            return services;
        }
    }
}
