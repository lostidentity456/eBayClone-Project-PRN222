-- Extra columns and tables that the application needs.
-- Run after 01_schema.sql. The original tables stay unchanged; we only ADD.
USE CloneEbayDB;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
GO

ALTER TABLE [User] ADD
    [isEmailVerified] BIT NOT NULL DEFAULT 0,
    [emailVerifyToken] NVARCHAR(100) NULL,
    [isLocked] BIT NOT NULL DEFAULT 0,
    [sellerStatus] NVARCHAR(20) NOT NULL DEFAULT 'none',
    [adminLevel] NVARCHAR(20) NULL,
    [createdAt] DATETIME NULL;

ALTER TABLE [Product] ADD
    [status] NVARCHAR(20) NOT NULL DEFAULT 'active',
    [condition] NVARCHAR(30) NULL,
    [createdAt] DATETIME NULL,
    [reservePrice] DECIMAL(10,2) NULL,
    [buyItNowPrice] DECIMAL(10,2) NULL,
    [auctionStatus] NVARCHAR(20) NULL,
    [winnerId] INT NULL FOREIGN KEY REFERENCES [User](id);

ALTER TABLE [OrderTable] ADD
    [sellerId] INT NULL FOREIGN KEY REFERENCES [User](id),
    [subtotal] DECIMAL(10,2) NOT NULL DEFAULT 0,
    [shippingFee] DECIMAL(10,2) NOT NULL DEFAULT 0,
    [discountAmount] DECIMAL(10,2) NOT NULL DEFAULT 0,
    [couponCode] NVARCHAR(50) NULL,
    [source] NVARCHAR(20) NOT NULL DEFAULT 'Cart',
    [paymentDueAt] DATETIME NULL,
    [cancelReason] NVARCHAR(200) NULL,
    [deliveredAt] DATETIME NULL,
    [refundedAmount] DECIMAL(10,2) NOT NULL DEFAULT 0;

ALTER TABLE [Bid] ADD [isAutomatic] BIT NOT NULL DEFAULT 0;

ALTER TABLE [Feedback] ADD [score] INT NOT NULL DEFAULT 0;

ALTER TABLE [Payment] ADD [transactionId] NVARCHAR(100) NULL;

ALTER TABLE [Review] ADD
    [sellerReply] NVARCHAR(MAX) NULL,
    [isHidden] BIT NOT NULL DEFAULT 0;

ALTER TABLE [Message] ADD [isRead] BIT NOT NULL DEFAULT 0;

ALTER TABLE [Coupon] ADD
    [sellerId] INT NULL FOREIGN KEY REFERENCES [User](id),
    [usedCount] INT NOT NULL DEFAULT 0;

-- Dispute = "item not received" case (eBay style).
ALTER TABLE [Dispute] ADD
    [reason] NVARCHAR(100) NULL,
    [sellerResponse] NVARCHAR(MAX) NULL,
    [createdAt] DATETIME NULL,
    [sellerDeadline] DATETIME NULL,
    [escalatedAt] DATETIME NULL,
    [outcome] NVARCHAR(30) NULL,
    [refundAmount] DECIMAL(10,2) NOT NULL DEFAULT 0,
    [decidedBy] INT NULL FOREIGN KEY REFERENCES [User](id),
    [closedAt] DATETIME NULL;

-- ReturnRequest = eBay-style return (also "not as described").
ALTER TABLE [ReturnRequest] ADD
    [reasonCode] NVARCHAR(30) NOT NULL DEFAULT 'ChangedMind',
    [isNotAsDescribed] BIT NOT NULL DEFAULT 0,
    [returnShippingPaidBy] NVARCHAR(10) NOT NULL DEFAULT 'buyer',
    [sellerDeadline] DATETIME NULL,
    [partialRefundOffer] DECIMAL(10,2) NULL,
    [sellerNote] NVARCHAR(500) NULL,
    [buyerShipBy] DATETIME NULL,
    [returnTracking] NVARCHAR(100) NULL,
    [returnShippedAt] DATETIME NULL,
    [returnDeliveredAt] DATETIME NULL,
    [sellerRefundBy] DATETIME NULL,
    [refundAmount] DECIMAL(10,2) NOT NULL DEFAULT 0,
    [escalatedAt] DATETIME NULL,
    [outcome] NVARCHAR(30) NULL,
    [decisionNote] NVARCHAR(500) NULL,
    [decidedBy] INT NULL FOREIGN KEY REFERENCES [User](id),
    [closedAt] DATETIME NULL;

-- Return policy of each seller.
ALTER TABLE [Store] ADD
    [acceptsReturns] BIT NOT NULL DEFAULT 1,
    [returnDays] INT NOT NULL DEFAULT 30,
    [returnShippingPaidBy] NVARCHAR(10) NOT NULL DEFAULT 'buyer',
    [payoutSchedule] NVARCHAR(10) NOT NULL DEFAULT 'daily';
GO

CREATE TABLE [Notification] (
    [id] INT IDENTITY(1,1) PRIMARY KEY,
    [userId] INT NOT NULL FOREIGN KEY REFERENCES [User](id),
    [title] NVARCHAR(200) NOT NULL,
    [content] NVARCHAR(MAX) NULL,
    [link] NVARCHAR(300) NULL,
    [type] NVARCHAR(30) NOT NULL DEFAULT 'system',
    [isRead] BIT NOT NULL DEFAULT 0,
    [createdAt] DATETIME NOT NULL
);

CREATE TABLE [CartItem] (
    [id] INT IDENTITY(1,1) PRIMARY KEY,
    [userId] INT NOT NULL FOREIGN KEY REFERENCES [User](id),
    [productId] INT NOT NULL FOREIGN KEY REFERENCES [Product](id),
    [quantity] INT NOT NULL,
    [addedAt] DATETIME NOT NULL,
    CONSTRAINT UQ_CartItem_User_Product UNIQUE ([userId], [productId])
);

CREATE TABLE [SystemFeedback] (
    [id] INT IDENTITY(1,1) PRIMARY KEY,
    [userId] INT NOT NULL FOREIGN KEY REFERENCES [User](id),
    [subject] NVARCHAR(200) NOT NULL,
    [content] NVARCHAR(MAX) NOT NULL,
    [status] NVARCHAR(20) NOT NULL DEFAULT 'Open',
    [adminReply] NVARCHAR(MAX) NULL,
    [createdAt] DATETIME NOT NULL
);

-- Proxy bidding: the secret maximum bid of each bidder (one row per bidder and auction).
CREATE TABLE [ProxyBid] (
    [id] INT IDENTITY(1,1) PRIMARY KEY,
    [productId] INT NOT NULL FOREIGN KEY REFERENCES [Product](id),
    [bidderId] INT NOT NULL FOREIGN KEY REFERENCES [User](id),
    [maxAmount] DECIMAL(10,2) NOT NULL,
    [placedAt] DATETIME NOT NULL,
    CONSTRAINT UQ_ProxyBid_Product_Bidder UNIQUE ([productId], [bidderId])
);

-- Second chance offer: the seller offers the item to a non-winning bidder.
CREATE TABLE [SecondChanceOffer] (
    [id] INT IDENTITY(1,1) PRIMARY KEY,
    [productId] INT NOT NULL FOREIGN KEY REFERENCES [Product](id),
    [sellerId] INT NOT NULL FOREIGN KEY REFERENCES [User](id),
    [buyerId] INT NOT NULL FOREIGN KEY REFERENCES [User](id),
    [price] DECIMAL(10,2) NOT NULL,
    [status] NVARCHAR(20) NOT NULL,
    [createdAt] DATETIME NOT NULL,
    [expiresAt] DATETIME NOT NULL,
    [orderId] INT NULL FOREIGN KEY REFERENCES [OrderTable](id)
);

-- Feedback for each transaction (eBay style). The Feedback table keeps the summary of each seller.
CREATE TABLE [TransactionFeedback] (
    [id] INT IDENTITY(1,1) PRIMARY KEY,
    [orderId] INT NOT NULL FOREIGN KEY REFERENCES [OrderTable](id),
    [fromUserId] INT NOT NULL FOREIGN KEY REFERENCES [User](id),
    [toUserId] INT NOT NULL FOREIGN KEY REFERENCES [User](id),
    [role] NVARCHAR(10) NOT NULL,            -- buyer = from the buyer, seller = from the seller
    [rating] INT NOT NULL,                   -- 1 positive, 0 neutral, -1 negative
    [comment] NVARCHAR(500) NOT NULL,
    [createdAt] DATETIME NOT NULL,
    [itemAsDescribed] INT NULL,              -- detailed seller ratings, 1-5
    [communication] INT NULL,
    [shippingTime] INT NULL,
    [shippingCharges] INT NULL,
    [reply] NVARCHAR(500) NULL,
    [repliedAt] DATETIME NULL,
    [revisionRequestedAt] DATETIME NULL,
    [revisionReason] NVARCHAR(300) NULL,
    [revisedAt] DATETIME NULL,
    [originalRating] INT NULL,
    [isHidden] BIT NOT NULL DEFAULT 0,
    [hiddenReason] NVARCHAR(200) NULL,
    CONSTRAINT UQ_TransactionFeedback_Order_From UNIQUE ([orderId], [fromUserId]),
    CONSTRAINT CK_TransactionFeedback_Rating CHECK ([rating] IN (-1, 0, 1))
);
GO

-- Indexes for fast search and dashboards
SET QUOTED_IDENTIFIER ON;
CREATE INDEX IX_Product_Status_Category ON [Product]([status], [categoryId]);
CREATE INDEX IX_Product_Seller ON [Product]([sellerId]);
CREATE INDEX IX_Order_Buyer ON [OrderTable]([buyerId]);
CREATE INDEX IX_Order_Seller ON [OrderTable]([sellerId]);
CREATE INDEX IX_Message_Pair ON [Message]([senderId], [receiverId], [timestamp]);
CREATE INDEX IX_Notification_User ON [Notification]([userId], [isRead]);
CREATE UNIQUE INDEX UX_Inventory_Product ON [Inventory]([productId]) WHERE [productId] IS NOT NULL;
CREATE INDEX IX_Product_Auction ON [Product]([isAuction], [auctionStatus], [auctionEndTime]);
CREATE INDEX IX_Order_Status_Due ON [OrderTable]([status], [paymentDueAt]);
CREATE INDEX IX_SecondChanceOffer_Buyer ON [SecondChanceOffer]([buyerId], [status]);
CREATE INDEX IX_TransactionFeedback_To ON [TransactionFeedback]([toUserId], [createdAt]);
-- Seller finances: each sale, fee, refund and payout (eBay "Payments").
CREATE TABLE [Payout] (
    [id] INT IDENTITY(1,1) PRIMARY KEY,
    [sellerId] INT NOT NULL FOREIGN KEY REFERENCES [User](id),
    [amount] DECIMAL(10,2) NOT NULL,
    [status] NVARCHAR(20) NOT NULL,
    [kind] NVARCHAR(20) NOT NULL,
    [destination] NVARCHAR(100) NOT NULL,
    [reference] NVARCHAR(40) NULL,
    [createdAt] DATETIME NOT NULL,
    [sentAt] DATETIME NULL
);
CREATE INDEX IX_Payout_Seller ON [Payout]([sellerId], [createdAt]);

CREATE TABLE [SellerLedger] (
    [id] INT IDENTITY(1,1) PRIMARY KEY,
    [sellerId] INT NOT NULL FOREIGN KEY REFERENCES [User](id),
    [orderId] INT NULL FOREIGN KEY REFERENCES [OrderTable](id),
    [productId] INT NULL FOREIGN KEY REFERENCES [Product](id),
    [payoutId] INT NULL FOREIGN KEY REFERENCES [Payout](id),
    [type] NVARCHAR(30) NOT NULL,
    [amount] DECIMAL(10,2) NOT NULL,
    [description] NVARCHAR(200) NULL,
    [createdAt] DATETIME NOT NULL,
    [availableAt] DATETIME NULL,
    [sourceKey] NVARCHAR(60) NULL
);
CREATE UNIQUE INDEX UX_SellerLedger_SourceKey ON [SellerLedger]([sourceKey]) WHERE [sourceKey] IS NOT NULL;
CREATE INDEX IX_SellerLedger_Seller ON [SellerLedger]([sellerId], [createdAt]);

-- Selling limits: a seller asks for higher monthly limits.
CREATE TABLE [SellingLimitRequest] (
    [id] INT IDENTITY(1,1) PRIMARY KEY,
    [sellerId] INT NOT NULL FOREIGN KEY REFERENCES [User](id),
    [currentItems] INT NOT NULL,
    [currentValue] DECIMAL(12,2) NOT NULL,
    [requestedItems] INT NOT NULL,
    [requestedValue] DECIMAL(12,2) NOT NULL,
    [reason] NVARCHAR(500) NOT NULL,
    [status] NVARCHAR(20) NOT NULL,
    [createdAt] DATETIME NOT NULL,
    [approvedItems] INT NULL,
    [approvedValue] DECIMAL(12,2) NULL,
    [decidedBy] INT NULL FOREIGN KEY REFERENCES [User](id),
    [decidedAt] DATETIME NULL,
    [decisionNote] NVARCHAR(300) NULL
);
CREATE INDEX IX_SellingLimitRequest_Seller ON [SellingLimitRequest]([sellerId], [status]);

CREATE INDEX IX_ReturnRequest_Order ON [ReturnRequest]([orderId], [status]);
CREATE INDEX IX_Dispute_Order ON [Dispute]([orderId], [status]);
CREATE UNIQUE INDEX UX_Store_Seller ON [Store]([sellerId]) WHERE [sellerId] IS NOT NULL;
GO
