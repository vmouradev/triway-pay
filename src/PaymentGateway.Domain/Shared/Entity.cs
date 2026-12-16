using System;

namespace PaymentGateway.Domain.Shared
{
    public abstract class Entity
    {
        public Guid Id { get; protected set; }

        protected Entity(Guid id)
        {
            if (id == Guid.Empty)
                throw new ArgumentException("O ID da entidade não pode ser vazio", nameof(id));

            Id = id;
        }

        protected Entity()
        {
        }

        public override bool Equals(object? obj)
        {
            return obj is Entity entity &&
                Id == entity.Id;
        }

        public override int GetHashCode()
        {
            return Id.GetHashCode();
        }
    }
}