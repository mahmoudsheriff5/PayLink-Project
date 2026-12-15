namespace PayLinkApi.Modules.PaymentProcessing.Entities;

// Stores the dynamic biller service input value submitted with a payment.
public class PaymentInputValue
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid PaymentId { get; set; }
    public Guid ServiceFieldId { get; set; }

    public string FieldValue { get; set; } = string.Empty;

    public Payment Payment { get; set; } = null!;
}
