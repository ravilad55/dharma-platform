namespace Dharma.Infrastructure.Persistence;

/// <summary>Names and limits of the order-action schema (doc 28 §20.2).</summary>
public static class OrderPersistenceRules
{
    public const string OrderVersionConstraint = "CK_orders_version_positive";
    public const string ReservationDeadlineConstraint = "CK_orders_reservation_deadline";
    public const string ActionOperationConstraint = "CK_order_action_requests_operation";
    public const string ActionActorConstraint = "CK_order_action_requests_actor";
    public const string ActionHistoryConstraint = "CK_order_action_requests_history";
    public const string ActionVersionConstraint = "CK_order_action_requests_version";

    public const int OperationMaxLength = 20;
    public const int RequestKeyMaxLength = 120;
    public const int RequestFingerprintMaxLength = 64;
    public const int ActorTypeMaxLength = 10;
    public const int ReasonCodeMaxLength = 30;
    public const int NoteMaxLength = 500;
    public const int CorrelationIdMaxLength = 128;
}
