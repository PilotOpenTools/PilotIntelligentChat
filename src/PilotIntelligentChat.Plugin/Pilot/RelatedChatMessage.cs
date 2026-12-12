using System;
using System.Collections.Generic;
using Ascon.Pilot.SDK.Data;

namespace PilotIntelligentChat.Plugin.Pilot
{
    /// <summary>
    /// Сообщение, собранное IMessageBuilder, с другим типом и связанным сообщением: билдер умеет только текст, а ответ и правка в клиенте
    /// это тот же текст с типом MessageAnswer или EditTextMessage и RelatedMessageId. Принимает ли клиент чужую реализацию IChatMessage, проверяется на живом клиенте.
    /// </summary>
    internal sealed class RelatedChatMessage : IChatMessage
    {
        private readonly IChatMessage _inner;

        public RelatedChatMessage(IChatMessage inner, MessageType type, Guid relatedMessageId)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            Type = type;
            RelatedMessageId = relatedMessageId;
        }

        public Guid Id => _inner.Id;
        public byte[] Data => _inner.Data;
        public int CreatorId => _inner.CreatorId;
        public DateTime? ServerDateUtc => _inner.ServerDateUtc;
        public DateTime ClientDateUtc => _inner.ClientDateUtc;
        public Guid ChatId => _inner.ChatId;
        public Guid? RelatedMessageId { get; }
        public MessageType Type { get; }
        public IReadOnlyCollection<IChatMessage> RelatedMessages => _inner.RelatedMessages;

        public T GetData<T>() => _inner.GetData<T>();
    }
}
