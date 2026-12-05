CREATE INDEX "managed_jobs_month" ON "managed_jobs" USING btree ("month");--> statement-breakpoint
CREATE INDEX "managed_jobs_expires_at" ON "managed_jobs" USING btree ("expiresAt");