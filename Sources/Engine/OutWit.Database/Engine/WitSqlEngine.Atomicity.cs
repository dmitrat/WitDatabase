using OutWit.Database.Core.Interfaces;
using OutWit.Database.Parser.Statements;
using OutWit.Database.Sql;
using OutWit.Database.Statements;

namespace OutWit.Database.Engine;

/// <summary>
/// Running a statement so that it either happens completely or not at all.
/// </summary>
public sealed partial class WitSqlEngine
{
    #region Constants

    /// <summary>
    /// The savepoint set before a statement inside a transaction. It is there only while the statement
    /// runs, and the control character keeps it apart from a name that somebody has chosen.
    /// </summary>
    private const string STATEMENT_SAVEPOINT = "\u0001statement";

    #endregion

    #region Atomicity

    /// <summary>
    /// Runs one statement so that it either happens completely or not at all.
    /// </summary>
    /// <param name="executor">The executor of the statement.</param>
    /// <param name="statement">The statement.</param>
    /// <returns>The result of the statement.</returns>
    /// <remarks>
    /// A multi-row DML that failed part-way used to leave the rows it had already written: an INSERT
    /// that threw on the third row kept the first two, and an UPDATE that threw on a later row left
    /// an earlier one changed. Both were confirmed by the 2026-07 audit and are closed here.
    ///
    /// <b>Why not validate every row first.</b> That was the obvious fix and it is wrong:
    /// intra-statement uniqueness depends on the earlier rows already being present, so a
    /// pre-validating INSERT would happily accept two rows with the same key. A statement is a unit
    /// of work, and the mechanism for a unit of work already exists.
    ///
    /// <b>What else this closes.</b> Autocommit opened no transaction at all, which meant nothing on
    /// that path was ever committed or flushed - the crash runner's C3 control showed a killed
    /// process losing every autocommit row <i>and the table it created</i>, because none of it had
    /// reached the file. A statement-scoped transaction commits, and committing flushes.
    ///
    /// <b>The cost, stated rather than buried.</b> Every autocommit write now pays a commit, and a
    /// commit flushes. That is the price of the D in ACID on this path and it is what PostgreSQL,
    /// SQL Server and SQLite all charge; phase 5 measures it rather than guessing.
    ///
    /// Only data-modifying statements are wrapped. A SELECT needs no transaction, and the
    /// transaction-control statements are how a caller opens one explicitly - wrapping those would
    /// mean BEGIN opening a transaction inside a transaction.
    /// </remarks>
    private WitSqlResult ExecuteAtomically(StatementExecutor executor, WitSqlStatement statement)
    {
        JoinTransaction();

        // A database built without transactions cannot be given one, and asking would throw. That
        // configuration has traded atomicity away deliberately - `Transactions=false` in the
        // connection string, or WithoutTransactions() - so the statement runs as it always did.
        if (m_currentTransaction != null || !m_database.SupportsTransactions || !ModifiesData(statement))
            return ExecuteInTransaction(executor, statement);

        // The handle rolls back if the commit below never runs, which is what makes a statement that
        // throws part-way leave nothing behind.
        using var transaction = BeginTransaction();

        var result = executor.Execute(statement);

        Commit();

        return result;
    }

    /// <summary>
    /// Runs one statement and, where a transaction is open, takes back what it did if it fails.
    /// </summary>
    /// <param name="executor">The executor of the statement.</param>
    /// <param name="statement">The statement.</param>
    /// <returns>The result of the statement.</returns>
    /// <remarks>
    /// In 15.1.0 and before a statement was whole only outside a transaction. Inside one, an INSERT
    /// that failed on its third row kept the first two, and the COMMIT of a caller who had handled the
    /// error made them permanent. The transaction itself stays open and keeps what the statements
    /// before did, as in SQLite, SQL Server and MySQL.
    /// </remarks>
    internal WitSqlResult ExecuteInTransaction(StatementExecutor executor, WitSqlStatement statement)
    {
        if (m_currentTransaction is not ITransactionWithSavepoints transaction
            || !ModifiesData(statement)
            || transaction.HasSavepoint(STATEMENT_SAVEPOINT))
        {
            return executor.Execute(statement);
        }

        CreateSavepoint(STATEMENT_SAVEPOINT);

        WitSqlResult result;
        try
        {
            result = executor.Execute(statement);
        }
        catch
        {
            TakeStatementBack(transaction);
            throw;
        }

        ReleaseSavepoint(STATEMENT_SAVEPOINT);

        return result;
    }

    private void TakeStatementBack(ITransactionWithSavepoints transaction)
    {
        // A failure may have ended the transaction as well, and then nothing of the statement is left.
        if (transaction != m_currentTransaction || transaction.State != TransactionState.Active)
            return;

        RollbackToSavepoint(STATEMENT_SAVEPOINT);
        ReleaseSavepoint(STATEMENT_SAVEPOINT);
    }

    /// <remarks>
    /// <c>CALL</c> is here because a procedure body is a list of statements and any of them may
    /// write. Left out, each body statement opened and committed its own transaction, so a body that
    /// failed on its third statement kept the first two - measured, and exactly the class
    /// <see cref="ExecuteAtomically"/> exists to close. A call is one statement to the caller, so it
    /// has to be one unit of work.
    /// </remarks>
    private static bool ModifiesData(WitSqlStatement statement) =>
        statement is WitSqlStatementInsert
            or WitSqlStatementUpdate
            or WitSqlStatementDelete
            or WitSqlStatementMerge
            or WitSqlStatementCall;

    #endregion
}
