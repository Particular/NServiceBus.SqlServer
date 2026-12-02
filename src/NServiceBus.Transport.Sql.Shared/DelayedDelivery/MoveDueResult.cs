namespace NServiceBus.Transport.Sql.Shared
{
    using System;

    abstract record MoveDueResult
    {
        MoveDueResult() { }

        public sealed record LockNotAcquired : MoveDueResult;

        /// <param name="NextDue">When the earliest delayed message left in the table is due, on this machine's clock. <see cref="DateTime.MinValue"/> when the table is empty.</param>
        /// <param name="MovedMessages">How many messages the move took from the delayed table.</param>
        /// <param name="Lag">How long that message had already been due, by the database clock. Zero when it is not due yet.</param>
        public sealed record Moved(DateTime NextDue, int MovedMessages, TimeSpan Lag = default) : MoveDueResult;
    }
}
