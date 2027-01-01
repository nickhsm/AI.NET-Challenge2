using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace TicketServiceBot.API;

public static class ChatMvcExtensions
{
    public static IMvcBuilder AddChatControllers(this IServiceCollection services)
    {
        return services.AddControllers(options =>
            {
                options.ModelBindingMessageProvider.SetMissingRequestBodyRequiredValueAccessor(
                    () => "Een aanvraagtekst is verplicht.");
            })
            .AddJsonOptions(options => options.AllowInputFormatterExceptionMessages = false)
            .ConfigureApiBehaviorOptions(options =>
            {
                var defaultResponse = options.InvalidModelStateResponseFactory;
                options.InvalidModelStateResponseFactory = context =>
                {
                    foreach (var entry in context.ModelState.Values)
                    {
                        for (var index = 0; index < entry.Errors.Count; index++)
                        {
                            if (entry.Errors[index].Exception is not null)
                                entry.Errors[index] = new ModelError("De aanvraag bevat ongeldige JSON.");
                        }
                    }

                    var result = defaultResponse(context);
                    if (result is ObjectResult { Value: ValidationProblemDetails problem })
                        problem.Title = "De aanvraag bevat één of meer validatiefouten.";
                    return result;
                };
            });
    }
}
