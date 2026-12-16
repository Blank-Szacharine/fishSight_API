using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore;

namespace fishSight_API.Entities;

public partial class FinsapContext : DbContext
{
    public FinsapContext()
    {
    }

    public FinsapContext(DbContextOptions<FinsapContext> options)
        : base(options)
    {
    }

    public virtual DbSet<Environment> Environments { get; set; }

    public virtual DbSet<Fish> Fish { get; set; }

    public virtual DbSet<FishDescription> FishDescriptions { get; set; }

    public virtual DbSet<FishFamily> FishFamilies { get; set; }

    public virtual DbSet<FishLength> FishLengths { get; set; }

    public virtual DbSet<LocalName> LocalNames { get; set; }

    public virtual DbSet<Region> Regions { get; set; }

    public virtual DbSet<WaterEnvironment> WaterEnvironments { get; set; }

    public virtual DbSet<WaterTbl> WaterTbls { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // The tables live in the "finsap" schema on SQL Server (migrated from MariaDB).
        modelBuilder.HasDefaultSchema("finsap");

        modelBuilder.Entity<Environment>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("PRIMARY");

            entity.ToTable("environment");

            entity.HasIndex(e => e.FishId, "fish_loc");

            entity.HasIndex(e => e.RegionId, "reg_id");

            entity.Property(e => e.Id)
                .HasColumnName("id");
            entity.Property(e => e.FishId)
                .HasColumnName("fish_id");
            entity.Property(e => e.RegionId)
                .HasColumnName("region_id");

            entity.HasOne(d => d.Fish).WithMany(p => p.Environments)
                .HasForeignKey(d => d.FishId)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("fish_loc");

            entity.HasOne(d => d.Region).WithMany(p => p.Environments)
                .HasForeignKey(d => d.RegionId)
                .HasConstraintName("reg_id");
        });

        modelBuilder.Entity<Fish>(entity =>
        {
            entity.HasKey(e => e.FishId).HasName("PRIMARY");

            entity.ToTable("fish");

            entity.Property(e => e.FishId)
                .HasColumnName("fish_id");
            entity.Property(e => e.FishImg).HasColumnName("fish_img");
            entity.Property(e => e.GeneralName)
                .HasMaxLength(50)
                .HasColumnName("general_name");
            entity.Property(e => e.ScientificName)
                .HasMaxLength(50)
                .HasColumnName("scientific_name");
        });

        modelBuilder.Entity<FishDescription>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("PRIMARY");

            entity.ToTable("fish_description");

            entity.HasIndex(e => e.FishFamily, "family");

            entity.HasIndex(e => e.FishId, "fish");

            entity.Property(e => e.Id)
                .HasColumnName("id");
            entity.Property(e => e.Biology).HasColumnName("biology");
            entity.Property(e => e.Description).HasColumnName("description");
            entity.Property(e => e.Distribution).HasColumnName("distribution");
            entity.Property(e => e.FishFamily)
                .HasColumnName("fish_family");
            entity.Property(e => e.FishId)
                .HasColumnName("fish_id");
            entity.Property(e => e.LifeCycle).HasColumnName("life_cycle");

            entity.HasOne(d => d.FishFamilyNavigation).WithMany(p => p.FishDescriptions)
                .HasForeignKey(d => d.FishFamily)
                .HasConstraintName("family");

            entity.HasOne(d => d.Fish).WithMany(p => p.FishDescriptions)
                .HasForeignKey(d => d.FishId)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("fish");
        });

        modelBuilder.Entity<FishFamily>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("PRIMARY");

            entity.ToTable("fish_family");

            entity.Property(e => e.Id)
                .HasColumnName("id");
            entity.Property(e => e.Description).HasColumnName("description");
            entity.Property(e => e.Family).HasColumnName("family");
        });

        modelBuilder.Entity<FishLength>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("PRIMARY");

            entity.ToTable("fish_length");

            entity.HasIndex(e => e.FishId, "fish_length");

            entity.Property(e => e.Id)
                .HasColumnName("id");
            entity.Property(e => e.FishId)
                .HasColumnName("fish_id");
            entity.Property(e => e.Maturity)
                .HasMaxLength(255)
                .HasColumnName("maturity");
            entity.Property(e => e.MaxLength)
                .HasMaxLength(255)
                .HasColumnName("max_length");
            entity.Property(e => e.Other)
                .HasMaxLength(255)
                .HasColumnName("other");

            entity.HasOne(d => d.Fish).WithMany(p => p.FishLengths)
                .HasForeignKey(d => d.FishId)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("fish_length");
        });

        modelBuilder.Entity<LocalName>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("PRIMARY");

            entity.ToTable("local_names");

            entity.HasIndex(e => e.FishId, "local_name");

            entity.Property(e => e.Id)
                .HasColumnName("id");
            entity.Property(e => e.FishId)
                .HasColumnName("fish_id");
            entity.Property(e => e.LocalName1)
                .HasMaxLength(50)
                .HasColumnName("local_name");

            entity.HasOne(d => d.Fish).WithMany(p => p.LocalNames)
                .HasForeignKey(d => d.FishId)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("local_name");
        });

        modelBuilder.Entity<Region>(entity =>
        {
            entity.HasKey(e => e.RegionId).HasName("PRIMARY");

            entity.ToTable("region");

            entity.Property(e => e.RegionId)
                .HasColumnName("region_id");
            entity.Property(e => e.RegionName)
                .HasMaxLength(50)
                .HasColumnName("region_name");
        });

        modelBuilder.Entity<WaterEnvironment>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("PRIMARY");

            entity.ToTable("water_environment");

            entity.HasIndex(e => e.FishId, "fish_id");

            entity.HasIndex(e => e.WaterId, "water");

            entity.Property(e => e.Id)
                .HasColumnName("id");
            entity.Property(e => e.FishId)
                .HasColumnName("fish_id");
            entity.Property(e => e.WaterId)
                .HasColumnName("water_id");

            entity.HasOne(d => d.Fish).WithMany(p => p.WaterEnvironments)
                .HasForeignKey(d => d.FishId)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("fish_id");

            entity.HasOne(d => d.Water).WithMany(p => p.WaterEnvironments)
                .HasForeignKey(d => d.WaterId)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("water");
        });

        modelBuilder.Entity<WaterTbl>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("PRIMARY");

            entity.ToTable("water_tbl");

            entity.Property(e => e.Id)
                .HasColumnName("id");
            entity.Property(e => e.WaterType)
                .HasMaxLength(50)
                .HasColumnName("water_type");
        });

        OnModelCreatingPartial(modelBuilder);
    }

    partial void OnModelCreatingPartial(ModelBuilder modelBuilder);
}
