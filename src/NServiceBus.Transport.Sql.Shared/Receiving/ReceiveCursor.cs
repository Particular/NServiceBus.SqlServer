namespace NServiceBus.Transport.Sql.Shared
{
    using System;
    using System.Threading;

    /// <summary>
    /// Where in the queue the next receive seeks from, shared between the receive loop and the concurrent receives it starts.
    /// </summary>
    /// <remarks>
    /// Messages are received in sequence number order, oldest first. Without anchoring, each attempt
    /// to pop the next message off the head of the queue requires wading past rows deleted by
    /// open transactions or ghost records. As the number of competing receivers increases, the
    /// number of deleted records and ghost records that must be skipped increases, which
    /// increases database load.
    /// <para>
    /// The anchor remembers how far into the queue we have received, so receive queries can seek
    /// past the contended head, reducing database load. Anchoring is on unless the
    /// <c>Receiving.DisableAnchoring</c> AppContext switch is set.
    /// </para>
    /// <para>
    /// Two anchors are held:
    /// <list type="bullet">
    /// <item>The highest received row version, or just before the lowest row a peek found if that is
    /// higher. It only moves forward.</item>
    /// <item>The sweep anchor: set when a row is found below the highest received row version, which
    /// receives would otherwise skip.</item>
    /// </list>
    /// Rows can be missed because a transaction rolled back, or because messages finished
    /// sending in a different order to the one they started in, so an earlier row shows up late.
    /// The sweep anchor is set when:
    /// <list type="bullet">
    /// <item>a local receive rolls back;</item>
    /// <item>the peek query finds a row below the highest received row version;</item>
    /// <item><see cref="QueuePeekerOptions.HeadSweepInterval"/> elapses, which sweeps from the
    /// start of the queue to catch anything the peek could not see.</item>
    /// </list>
    /// While set, receives seek from the sweep anchor instead, hopping from one missed row to the
    /// next, until a receive finds nothing below the highest received row version and the sweep ends.
    /// </para>
    /// <para>
    /// Every sweep request bumps a generation, even when the sweep anchor does not move, and the anchor a receive
    /// reads carries it. A sweep receive that started under an older generation may have skipped the requested row,
    /// so it leaves the sweep as it is. When the generation is unchanged, a sweep that is set now was already set when
    /// the anchor was read, so the receive was a sweep receive; that is how the two kinds of receive are told apart.
    /// </para>
    /// </remarks>
    class ReceiveCursor(bool anchoringEnabled, ReceiveMetrics metrics = null, string queue = null)
    {
        public ReceiveAnchor GetAnchor()
        {
            lock (stateLock)
            {
                var sweeping = sweepAnchor != NoSweep;
                return new ReceiveAnchor(sweeping ? sweepAnchor : highestReceivedRowVersion, sweepGeneration, sweeping);
            }
        }

        public long GetHighestReceivedRowVersion()
        {
            lock (stateLock)
            {
                return highestReceivedRowVersion;
            }
        }

        public void ApplyPeekResult(long lowestRowVersion)
        {
            var seekAfter = lowestRowVersion - 1;
            bool sweepRequested;
            lock (stateLock)
            {
                sweepRequested = seekAfter < highestReceivedRowVersion;
                if (sweepRequested)
                {
                    RequestSweep(seekAfter, SweepTrigger.Peek);
                }
                else
                {
                    AdvanceHighestReceived(seekAfter);
                }
            }

            if (sweepRequested)
            {
                metrics?.SweepRequested(queue, SweepTrigger.Peek);
            }
        }

        /// <summary>
        /// Sweeps from the start of the queue, finding rows stranded anywhere below the highest received row version
        /// </summary>
        public void SweepFromHead()
        {
            bool sweepRequested;
            lock (stateLock)
            {
                sweepRequested = highestReceivedRowVersion > 0;
                if (sweepRequested)
                {
                    RequestSweep(0, SweepTrigger.HeadSweepInterval);
                }
            }

            if (sweepRequested)
            {
                metrics?.SweepRequested(queue, SweepTrigger.HeadSweepInterval);
            }
        }

        /// <summary>
        /// Sweeps from just before a row that rolled back, so we rescan a failed row
        /// </summary>
        public void RescanFrom(long rowVersion)
        {
            var seekAfter = rowVersion - 1;
            bool sweepRequested;
            lock (stateLock)
            {
                sweepRequested = seekAfter < highestReceivedRowVersion;
                if (sweepRequested)
                {
                    RequestSweep(seekAfter, SweepTrigger.Rollback);
                }
            }

            if (sweepRequested)
            {
                metrics?.SweepRequested(queue, SweepTrigger.Rollback);
            }
        }

        /// <summary>
        /// Moves the anchor as soon as a receive returns, before the message is processed; the row is locked,
        /// so no other receive can take it, and a rollback calls <see cref="RescanFrom"/>.
        /// A received row above the highest received row version becomes the new highest. A sweep receive that
        /// found a row below it carries on from that row; otherwise the sweep is over. A receive that read the anchor
        /// under an older generation leaves the sweep alone, because a lower sweep was requested while it ran.
        /// </summary>
        /// <param name="usedAnchor">The anchor the receive read before its query.</param>
        /// <param name="receivedRowVersion">The row version of the received row, or <c>null</c> when the receive found none.</param>
        /// <param name="receiveDuration">Duration of the receive query, for metrics.</param>
        public void Received(ReceiveAnchor usedAnchor, long? receivedRowVersion, TimeSpan receiveDuration = default)
        {
            bool sweepReceive;
            var foundStrandedRow = false;
            string strandedRowTrigger = null;
            lock (stateLock)
            {
                sweepReceive = sweepAnchor != NoSweep && usedAnchor.Generation == sweepGeneration;
                if (sweepReceive)
                {
                    foundStrandedRow = receivedRowVersion < highestReceivedRowVersion;
                    if (foundStrandedRow)
                    {
                        strandedRowTrigger = sweepTrigger;
                        MoveSweepPast(receivedRowVersion.Value);
                    }
                    else
                    {
                        sweepAnchor = NoSweep;
                    }
                }

                if (!foundStrandedRow && receivedRowVersion is { } rowVersion)
                {
                    AdvanceHighestReceived(rowVersion);
                }
            }

            if (metrics is null)
            {
                return;
            }

            var anchor = usedAnchor.FromSweep ? ReceiveAnchorKind.Sweep
                : anchoringEnabled ? ReceiveAnchorKind.HighestReceived
                : ReceiveAnchorKind.None;

            if (receivedRowVersion is null)
            {
                metrics.NoMessageReceived(queue, anchor, receiveDuration);
                return;
            }

            metrics.MessageReceived(queue, anchor, receiveDuration);
            if (foundStrandedRow)
            {
                metrics.StrandedMessageReceived(queue, strandedRowTrigger);
            }
        }

        void RequestSweep(long seekAfter, string trigger)
        {
            if (seekAfter < sweepAnchor)
            {
                sweepAnchor = seekAfter;
                sweepTrigger = trigger;
            }

            sweepGeneration++;
        }

        void MoveSweepPast(long rowVersion)
        {
            if (sweepAnchor != NoSweep && rowVersion > sweepAnchor)
            {
                sweepAnchor = rowVersion;
            }
        }

        void AdvanceHighestReceived(long rowVersion)
        {
            if (anchoringEnabled && rowVersion > highestReceivedRowVersion)
            {
                highestReceivedRowVersion = rowVersion;
            }
        }

        const long NoSweep = long.MaxValue;

        readonly Lock stateLock = new();
        long highestReceivedRowVersion;
        long sweepAnchor = NoSweep;
        string sweepTrigger;
        long sweepGeneration;
    }

    /// <summary>
    /// Where a receive seeks from, the sweep generation the cursor was at when it was read, and whether it seeks from the sweep anchor.
    /// </summary>
    readonly record struct ReceiveAnchor(long SeekAfter, long Generation = 0, bool FromSweep = false);
}
