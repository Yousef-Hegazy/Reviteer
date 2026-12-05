CREATE TABLE "managed_attempts" (
	"accountId" text NOT NULL,
	"jobId" text NOT NULL,
	"attemptId" text NOT NULL,
	"ceiling" integer NOT NULL,
	"spent" integer,
	CONSTRAINT "managed_attempts_accountId_jobId_attemptId_pk" PRIMARY KEY("accountId","jobId","attemptId")
);
--> statement-breakpoint
CREATE TABLE "managed_entitlements" (
	"accountId" text PRIMARY KEY NOT NULL,
	"deviceHash" text NOT NULL,
	"enabled" boolean DEFAULT false NOT NULL,
	"monthlyJobs" integer NOT NULL
);
--> statement-breakpoint
CREATE TABLE "managed_jobs" (
	"accountId" text NOT NULL,
	"jobId" text NOT NULL,
	"month" text NOT NULL,
	"state" text NOT NULL,
	"rateVersion" text NOT NULL,
	"model" text NOT NULL,
	"estimate" integer NOT NULL,
	"spent" integer DEFAULT 0 NOT NULL,
	"dispatched" boolean DEFAULT false NOT NULL,
	"maxAttempts" integer NOT NULL,
	"maxInput" integer NOT NULL,
	"maxOutput" integer NOT NULL,
	"expiresAt" timestamp with time zone NOT NULL,
	CONSTRAINT "managed_jobs_accountId_jobId_pk" PRIMARY KEY("accountId","jobId")
);
--> statement-breakpoint
ALTER TABLE "managed_jobs" ADD CONSTRAINT "managed_jobs_accountId_managed_entitlements_accountId_fk" FOREIGN KEY ("accountId") REFERENCES "public"."managed_entitlements"("accountId") ON DELETE no action ON UPDATE no action;