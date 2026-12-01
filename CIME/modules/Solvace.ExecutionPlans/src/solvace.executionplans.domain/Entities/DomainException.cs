namespace solvace.executionplans.domain.Entities;

public class DomainException : Exception
{
    public DomainException(string message) : base(message)
    {
    }
}

/// <summary>0115: o épico tem item de trabalho rodando ou na fila — não exclui (409).</summary>
public class EpicBusyException(string message) : DomainException(message);
